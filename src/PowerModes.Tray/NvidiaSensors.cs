using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerModes.Tray;

internal sealed class NvidiaSensors
{
    private string? _luid;
    private Dictionary<string, long> _last = [];
    private long _when;
    private int _busySamples;

    // Never initialize NVML on a sleeping card. A memory allocation alone does not prove activity.
    public Telemetry Sample(Telemetry cpu)
    {
        try
        {
            _luid ??= FindAdapter();
            if (_luid == null) return cpu;
            var now = Environment.TickCount64;
            if (now - _when > 2500) { _last.Clear(); _busySamples = 0; }
            var engines = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Running Time"];
            if (engines == null) return cpu;
            Dictionary<string, long> current = [];
            long work = 0;
            foreach (string key in engines.Keys)
            {
                if (!key.Contains(_luid, StringComparison.OrdinalIgnoreCase)) continue;
                var ticks = engines[key].RawValue;
                current[key] = ticks;
                if (_last.TryGetValue(key, out var previous)) work += Math.Max(0, ticks - previous);
            }
            _last = current;
            _when = now;
            _busySamples = work >= 100_000 ? _busySamples + 1 : 0;
            if (_busySamples == 0) return cpu.WithGpu(false, Read);
            if (_busySamples < 2 || !File.Exists(Path.Combine(AppContext.BaseDirectory, "nvidia-approved.flag")))
                return cpu with { NvidiaActive = true };
            return cpu.WithGpu(true, Read);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            _busySamples = 0;
            return cpu;
        }
    }

    private static string? FindAdapter()
    {
        using var dx = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX");
        if (dx == null) return null;
        var names = new PerformanceCounterCategory("GPU Adapter Memory").GetInstanceNames();
        foreach (var id in dx.GetSubKeyNames())
        {
            using var subkey = dx.OpenSubKey(id);
            if (subkey?.GetValue("VendorId") is not 0x10de || subkey.GetValue("AdapterLuid") is not long luid) continue;
            var key = $"luid_0x{(uint)(luid >> 32):X8}_0x{(uint)luid:X8}_phys_0";
            if (names.Contains(key, StringComparer.OrdinalIgnoreCase)) return key;
        }
        return null;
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
