using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerModes.Tray;

internal sealed record GpuReadings(int? Load = null, long? Dedicated = null, long? Shared = null,
    bool? NvidiaPresent = null, string? ActiveProcess = null, long? NvidiaDedicated = null, long? MemoryCapacity = null)
{
    public long? MemoryUsed => NvidiaPresent == true ? NvidiaDedicated : Dedicated;
    public string MemoryText => Memory(MemoryUsed);
    public double? MemoryFraction => MemoryUsed is >= 0 && MemoryCapacity is > 0
        ? Math.Clamp((double)MemoryUsed.Value / MemoryCapacity.Value, 0, 1) : null;
    public string MemoryLabel(Telemetry sensors) => NvidiaPresent switch
    {
        true when sensors.VramTemperatureC is { } t => $"VRAM RTX · {t}°",
        true => S.RtxMemory,
        false => S.RadeonMemory,
        _ => S.VideoMemory
    };

    public string? MemoryHint => NvidiaPresent == null ? null :
        Locale.Format(S.MemoryUsage, NvidiaPresent == true ? "RTX 4060" : "Radeon 780M",
            MemoryText, Memory(MemoryCapacity));

    internal static GpuReadings Preview(bool active) => new(12, 1536L << 20, 512L << 20, active,
        NvidiaDedicated: active ? 5632L << 20 : null, MemoryCapacity: (active ? 8L : 4L) << 30);

    public string RadeonText => Locale.Format(S.RadeonStats, Load is { } load ? $"{load}%" : "—",
        Memory(Dedicated), Memory(Shared));
    private static string Memory(long? bytes) => bytes switch
    {
        null or < 0 => "—",
        < (1L << 30) => Locale.Format(S.GpuMiB, bytes.Value / (double)(1L << 20)),
        _ => Locale.Format(S.GpuGiB, bytes.Value / (double)(1L << 30))
    };

    public string? NvidiaLabel(Telemetry sensors) => NvidiaPresent == false ? S.GpuDetached :
        sensors is { NvidiaActive: false, GpuTemperatureC: null } ? S.Asleep :
        sensors is { NvidiaActive: true, GpuTemperatureC: null } ? S.GpuBusy : null;
}

internal sealed class GpuSensors
{
    private const int GraphicsClock = 0; // NVML_CLOCK_GRAPHICS
    private Dictionary<string, long> _last = new(StringComparer.OrdinalIgnoreCase);
    private long _when;
    private int _busySamples;
    private string? _nvidia;

    // Written by the installer once the owner has verified that NVML lets the card sleep.
    internal static bool IsApproved => File.Exists(Path.Combine(AppContext.BaseDirectory, "nvidia-approved.flag"));

    // Never initialize NVML on a sleeping card. A memory allocation alone does not prove activity.
    public (Telemetry Sensors, GpuReadings Readings) Sample(Telemetry cpu, PowerMode mode)
    {
        GpuReadings readings = new();
        try
        {
            var memory = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory();
            var shared = memory["Shared Usage"];
            var dedicated = memory["Dedicated Usage"];
            if (dedicated == null) return (cpu, readings);
            var (amd, nvidia, capacity) = FindAdapters(dedicated);
            readings = new(null, amd == null ? null : dedicated[amd]?.RawValue,
                amd == null ? null : shared?[amd]?.RawValue, nvidia != null,
                NvidiaDedicated: nvidia == null ? null : dedicated[nvidia]?.RawValue, MemoryCapacity: capacity);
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
            var (load, work, pid) = Measure(current, amd, nvidia, now);
            readings = readings with { Load = load };
            if (nvidia == null || work == null) return (cpu, readings);
            if (mode is PowerMode.Idle or PowerMode.Light or PowerMode.Medium)
            {
                _busySamples = 0;
                if (work == 0) return (cpu, readings);
                return (cpu with { NvidiaActive = true }, readings with { ActiveProcess = ProcessName(pid) });
            }
            _busySamples = work >= 100_000 ? _busySamples + 1 : 0;
            if (_busySamples == 0) return (cpu.WithGpu(false, Read), readings);
            if (_busySamples < 2 || !IsApproved)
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

    private static string? ProcessName(int? pid)
    {
        if (pid == null) return null;
        try
        {
            using var process = Process.GetProcessById(pid.Value);
            return $"{process.ProcessName} (PID {pid})";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return $"PID {pid}";
        }
    }

    internal (int? Load, long? NvidiaWork, int? ActivePid) Measure(Dictionary<string, long> current, string? amd, string? nvidia, long now)
    {
        var elapsed = now - _when;
        var valid = elapsed is > 0 and <= 2500;
        var sameNvidia = valid && nvidia != null && nvidia == _nvidia;
        if (!sameNvidia) _busySamples = 0;
        long work = 0;
        Dictionary<int, long> processes = [];
        // Processes share engines. Sum each engine's work, then report the busiest engine.
        Dictionary<string, long> totals = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, ticks) in current)
        {
            if (!valid || !_last.TryGetValue(key, out var previous)) continue;
            var delta = Math.Max(0, ticks - previous);
            if (sameNvidia && delta > 0 && key.Contains(nvidia!, StringComparison.OrdinalIgnoreCase))
            {
                work += delta;
                var end = key.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) ? key.IndexOf('_', 4) : -1;
                if (end > 4 && int.TryParse(key.AsSpan(4, end - 4), out var pid))
                    processes[pid] = processes.GetValueOrDefault(pid) + delta;
            }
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
        return (load, sameNvidia ? work : null, processes.Count == 0 ? null : processes.MaxBy(p => p.Value).Key);
    }

    private static (string? Amd, string? Nvidia, long? Capacity) FindAdapters(InstanceDataCollection instances)
    {
        using var dx = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX");
        if (dx == null) return default;
        string? amd = null, nvidia = null;
        long? amdCapacity = null, nvidiaCapacity = null;
        foreach (var id in dx.GetSubKeyNames())
        {
            using var subkey = dx.OpenSubKey(id);
            if (subkey?.GetValue("AdapterLuid") is not long luid || luid == 0) continue;
            var key = $"luid_0x{(uint)(luid >> 32):X8}_0x{(uint)luid:X8}_phys_0";
            if (!instances.Contains(key)) continue;
            var capacity = subkey.GetValue("DedicatedVideoMemory") as long?;
            if (subkey.GetValue("VendorId") is 0x10de) (nvidia, nvidiaCapacity) = (key, capacity);
            if (subkey.GetValue("VendorId") is 0x1002) (amd, amdCapacity) = (key, capacity);
        }
        return (amd, nvidia, nvidia == null ? amdCapacity : nvidiaCapacity);
    }

    private static (int?, int?, int?, int?) Read()
    {
        if (nvmlInit_v2() != 0) return default;
        try
        {
            if (nvmlDeviceGetHandleByIndex_v2(0, out var gpu) != 0) return default;
            int? core = nvmlDeviceGetTemperature(gpu, 0, out var t) == 0 ? (int)t : null;
            int? power = nvmlDeviceGetPowerUsage(gpu, out var mw) == 0 ? (int)Math.Round(mw / 1000.0) : null;
            int? mhz = nvmlDeviceGetClockInfo(gpu, GraphicsClock, out var clock) == 0 ? (int)clock : null;
            var memory = new Field { Id = 82 };
            int? vram = nvmlDeviceGetFieldValues(gpu, 1, ref memory) == 0 && memory.Error == 0
                && memory.Type == 1 && (uint)memory.Value is > 0 and < 150 ? (int)memory.Value : null;
            return (core, vram, power, mhz);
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
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetClockInfo(nint gpu, int type, out uint mhz);
    [DllImport("nvml.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetFieldValues(nint gpu, int count, ref Field field);
}
