using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using PowerModes.Core;

namespace PowerModes.Service;

public sealed record PreviewState(bool? OnBattery = null, string[]? RunningPaths = null, PowerMode[]? ActiveModes = null,
    string Boot = "preview-1", int Resume = 0, int Reset = 0, int? CpuTemperatureC = 44,
    int? CpuWatts = 9, int? CpuMhz = 2100, bool NvidiaActive = false,
    int? GpuTemperatureC = 68, int? VramTemperatureC = 72, int? GpuWatts = 95,
    int? Fan1Rpm = 2500, int? Fan2Rpm = 2500, int FnQ = 0, int? GpuMhz = 2100)
{
    public Telemetry Read() => new Telemetry(CpuTemperatureC, CpuWatts, CpuMhz, Fan1Rpm: Fan1Rpm, Fan2Rpm: Fan2Rpm)
        .WithGpu(NvidiaActive, () => (GpuTemperatureC, VramTemperatureC, GpuWatts, GpuMhz));
}

internal sealed class EnvironmentReader(string? previewFile) : IDisposable
{
    private PreviewState? _preview;
    private string? _boot;
    private long _nextScan;
    private AppRule[]? _rules;
    private string[] _paths = [];
    private Computer? _computer;
    private long _lastRead;
    private int _lastResume;

    public EnvironmentState Sample(AppRule[] rules, int resume)
    {
        if (previewFile != null)
        {
            if (!File.Exists(previewFile)) Storage.Save(previewFile, new PreviewState());
            _preview = JsonSerializer.Deserialize<PreviewState>(File.ReadAllText(previewFile), Protocol.Json)
                ?? throw new JsonException();
            if (_preview.RunningPaths?.Any(string.IsNullOrEmpty) == true || string.IsNullOrEmpty(_preview.Boot))
                throw new JsonException();
        }
        if (_boot is null || resume != _lastResume)
        {
            _boot = previewFile == null ? DetectBoot(_boot) : _preview!.Boot;
            _lastResume = resume;
            _nextScan = 0;
        }
        if (Environment.TickCount64 >= _nextScan || rules != _rules)
        {
            _rules = rules;
            _nextScan = Environment.TickCount64 + 1800;
            if (_preview?.RunningPaths is null) _paths = ReadProcesses(rules);
        }
        if (_computer != null && Environment.TickCount64 - _lastRead > 3500) Dispose();
        var battery = _preview?.OnBattery ?? (!GetSystemPowerStatus(out var status) || status.ACLineStatus != 1);
        return new(battery, _preview?.RunningPaths ?? _paths, _preview?.Boot ?? _boot,
            _preview?.Resume ?? resume, _preview?.Reset ?? 0, _preview?.ActiveModes, _preview?.FnQ ?? 0);
    }

    private static string[] ReadProcesses(IEnumerable<AppRule> rules)
    {
        var names = rules.Select(r => r.FileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return [];
        List<string> found = [];
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var image = process.ProcessName + ".exe";
                    if (!names.Contains(image) || process.SessionId == 0) continue;
                    try { found.Add(process.MainModule?.FileName ?? image); }
                    catch (System.ComponentModel.Win32Exception) { found.Add(image); }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        return found.ToArray();
    }

    private static string DetectBoot(string? previous)
    {
        try
        {
            // 0 = cold, 1 = Fast Startup. Skip hibernation and resume events.
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]")
            { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            while (reader.ReadEvent() is { } ev)
            {
                using (ev)
                {
                    if (ev.Properties.Count > 0 && Convert.ToInt32(ev.Properties[0].Value) is 0 or 1)
                        return $"{ev.RecordId}-{ev.TimeCreated?.ToUniversalTime().Ticks}";
                }
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or FormatException) { }
        return previous ?? "uptime-" + (DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64).Ticks / TimeSpan.TicksPerMinute);
    }

    public Telemetry Sensors()
    {
        if (_preview != null) return _preview.Read();
        try
        {
            _lastRead = Environment.TickCount64;
            if (_computer == null)
            {
                _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = false };
                _computer.Open();
            }
            var cpu = _computer.Hardware.First(h => h.HardwareType == HardwareType.Cpu);
            cpu.Update();
            var sensors = cpu.Sensors.Where(s => s.Value.HasValue && float.IsFinite(s.Value.Value)).ToArray();
            static int? Rounded(float? value) => value is { } v ? (int)Math.Round(v) : null;
            var temps = sensors.Where(s => s.SensorType == SensorType.Temperature);
            var temp = temps.FirstOrDefault(s => s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase)) ?? temps.FirstOrDefault();
            var power = sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Name.Contains("Package"));
            var clocks = sensors.Where(s => s.SensorType == SensorType.Clock && s.Name.Contains("Core"));
            return new(Rounded(temp?.Value), Rounded(power?.Value), Rounded(clocks.Average(s => s.Value)));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            Dispose();
            return new();
        }
    }

    public void Dispose()
    {
        _computer?.Close();
        _computer = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte ACLineStatus, Flags, Percent, Saver; public uint Life, Full; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
