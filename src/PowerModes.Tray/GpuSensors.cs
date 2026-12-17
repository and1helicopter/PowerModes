using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerModes.Tray;

internal sealed record GpuReadings(int? Load = null, long? Dedicated = null, long? Shared = null, bool? NvidiaPresent = null)
{
    public string RadeonText => Locale.Format(S.RadeonStats, Load is { } load ? $"{load}%" : "—",
        Memory(Dedicated), Memory(Shared));
    private static string Memory(long? bytes) => bytes switch
    {
        null => "—",
        < (1L << 30) => Locale.Format(S.GpuMiB, bytes.Value / (double)(1L << 20)),
        _ => Locale.Format(S.GpuGiB, bytes.Value / (double)(1L << 30))
    };

    public string? NvidiaLabel(Telemetry sensors) => NvidiaPresent == false ? S.GpuDetached :
        sensors.NvidiaActive == false ? S.Asleep :
        sensors is { NvidiaActive: true, GpuTemperatureC: null } ? S.GpuBusy : null;
}

internal sealed class GpuSensors
{
    private Dictionary<string, long> _last = new(StringComparer.OrdinalIgnoreCase);
    private long _when;
    private int _busySamples;
    private string? _nvidia;

    // Never initialize NVML on a sleeping card. A memory allocation alone does not prove activity.
    public (Telemetry Sensors, GpuReadings Readings) Sample(Telemetry cpu)
    {
        GpuReadings readings = new();
        try
        {
            var memory = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory();
            var shared = memory["Shared Usage"];
            var dedicated = memory["Dedicated Usage"];
            if (shared == null || dedicated == null) return (cpu, readings);
            var (amd, nvidia) = FindAdapters(shared);
            readings = new(null, amd == null ? null : dedicated[amd]?.RawValue,
                amd == null ? null : shared[amd]?.RawValue, nvidia != null);
            var engines = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Running Time"];
            if (engines == null) return (cpu, readings);
            var now = Environment.TickCount64;
            Dictionary<string, long> current = new(StringComparer.OrdinalIgnoreCase);
            foreach (string key in engines.Keys)
            {
                if ((amd != null && key.Contains(amd, StringComparison.OrdinalIgnoreCase)) ||
                    (nvidia != null && key.Contains(nvidia, StringComparison.OrdinalIgnoreCase)))
                    current[key] = engines[key].RawValue;
            }
            var (load, work) = Measure(current, amd, nvidia, now);
            readings = readings with { Load = load };
            if (nvidia == null || work == null) return (cpu, readings);
            _busySamples = work >= 100_000 ? _busySamples + 1 : 0;
            if (_busySamples == 0) return (cpu.WithGpu(false, Read), readings);
            if (_busySamples < 2 || !File.Exists(Path.Combine(AppContext.BaseDirectory, "nvidia-approved.flag")))
                return (cpu with { NvidiaActive = true }, readings);
            return (cpu.WithGpu(true, Read), readings);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            _busySamples = 0;
            _last.Clear();
            return (cpu, readings);
        }
    }

    internal (int? Load, long? NvidiaWork) Measure(Dictionary<string, long> current, string? amd, string? nvidia, long now)
    {
        var elapsed = now - _when;
        var valid = elapsed is > 0 and <= 2500;
        var sameNvidia = valid && nvidia != null && nvidia == _nvidia;
        if (!sameNvidia) _busySamples = 0;
        long work = 0;
        // Processes share engines. Sum each engine's work, then report the busiest engine.
        Dictionary<string, long> totals = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, ticks) in current)
        {
            if (!valid || !_last.TryGetValue(key, out var previous)) continue;
            var delta = Math.Max(0, ticks - previous);
            if (sameNvidia && key.Contains(nvidia!, StringComparison.OrdinalIgnoreCase)) work += delta;
            if (amd == null || !key.Contains(amd, StringComparison.OrdinalIgnoreCase)) continue;
            var index = key.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
            if (index < 0) continue;
            var engine = key[index..];
            totals[engine] = totals.GetValueOrDefault(engine) + delta;
        }
        _last = current;
        _when = now;
        _nvidia = nvidia;
        int? load = totals.Count == 0 ? null : (int)Math.Clamp(Math.Round(totals.Values.Max() / (elapsed * 100.0)), 0, 100);
        return (load, sameNvidia ? work : null);
    }

    private static (string? Amd, string? Nvidia) FindAdapters(InstanceDataCollection instances)
    {
        using var dx = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX");
        if (dx == null) return default;
        string? amd = null, nvidia = null;
        foreach (var id in dx.GetSubKeyNames())
        {
            using var subkey = dx.OpenSubKey(id);
            if (subkey?.GetValue("AdapterLuid") is not long luid || luid == 0) continue;
            var key = $"luid_0x{(uint)(luid >> 32):X8}_0x{(uint)luid:X8}_phys_0";
            if (!instances.Contains(key)) continue;
            if (subkey.GetValue("VendorId") is 0x10de) nvidia = key;
            if (subkey.GetValue("VendorId") is 0x1002) amd = key;
        }
        return (amd, nvidia);
    }

    private static (int?, int?, int?) Read()
    {
        if (nvmlInit_v2() != 0) return default;
        try
        {
            if (nvmlDeviceGetHandleByIndex_v2(0, out var gpu) != 0) return default;
            int? core = nvmlDeviceGetTemperature(gpu, 0, out var t) == 0 ? (int)t : null;
            int? power = nvmlDeviceGetPowerUsage(gpu, out var mw) == 0 ? (int)Math.Round(mw / 1000.0) : null;
            var memory = new Field { Id = 82 };
            int? vram = nvmlDeviceGetFieldValues(gpu, 1, ref memory) == 0 && memory.Error == 0
                && memory.Type == 1 && (uint)memory.Value is > 0 and < 150 ? (int)memory.Value : null;
            return (core, vram, power);
        }
        finally { nvmlShutdown(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Field
    {
        public uint Id, Scope;
        public long Time, Latency;
        public int Type, Error;
        public ulong Value;
    }
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlShutdown();
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetHandleByIndex_v2(int index, out nint gpu);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetTemperature(nint gpu, int sensor, out uint value);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetPowerUsage(nint gpu, out uint value);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetFieldValues(nint gpu, int count, ref Field field);
}
