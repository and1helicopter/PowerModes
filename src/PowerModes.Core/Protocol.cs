using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerModes.Core;

public static class Protocol
{
    public const string PreviewPipe = "PowerModes.DryRun";
    public const string ServicePipe = "PowerModes.Legion.v1";
    public const int MaxRequest = 256 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        IgnoreReadOnlyProperties = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12
    };
}

public record Hotkey(int Modifiers = 3, int Key = 0xC0)
{
    public bool Valid => Modifiers is > 0 and <= 15 &&
        Key is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5a or >= 0x70 and <= 0x87 or 0xC0;
}

public sealed record BehaviorSettings(bool StartWithWindows, PowerMode ModeAfterBoot,
    bool Notifications, Hotkey? Shortcut = null)
{
    public Hotkey Binding => Shortcut ?? new();
}

public sealed record Configuration(IReadOnlyDictionary<PowerMode, ModeSettings> Modes,
    AppRule[] Rules, BehaviorSettings Behavior)
{
    public static Configuration Fresh() => new(ModeSettings.Defaults, GameLibrary.Create(), new(true, PowerMode.Idle, true));

    public void Validate()
    {
        if (Modes is null || Modes.Count != 5 || Behavior is null || !Enum.IsDefined(Behavior.ModeAfterBoot)
            || !Behavior.Binding.Valid || Rules is null || Rules.Length > 256)
            throw new ArgumentException("Проверьте настройки и сочетание клавиш.");
        foreach (var mode in Enum.GetValues<PowerMode>())
        {
            if (!Modes.TryGetValue(mode, out var profile) || profile is null)
                throw new ArgumentException("Не хватает настроек режима.");
            profile.Validate(mode);
        }
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in Rules)
        {
            if (rule is null || !Enum.IsDefined(rule.Mode) || !Enum.IsDefined(rule.Gpu)
                || string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 160 || rule.Name.Any(char.IsControl)
                || rule.ImageName is { } image && (Path.GetFileName(image) != image || !IsExecutable(image))
                || rule.ExecutablePath is { } path && (!IsLocalExecutable(path) || !paths.Add(path)))
                throw new ArgumentException("Укажите уникальный локальный путь к файлу .exe.");
        }
    }

    private static bool IsExecutable(string file) => file.Length is > 4 and <= 512
        && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !file.Any(char.IsControl);

    public static bool IsLocalExecutable(string path) => IsExecutable(path) && char.IsAsciiLetter(path[0])
        && path[1] == ':' && path[2] == '\\' && path.IndexOfAny(['"', '*', '?', '<', '>', '|', '/']) < 0
        && !path[2..].Contains(':') && Path.GetFullPath(path).Equals(path, StringComparison.OrdinalIgnoreCase);
}

public sealed record Request(string Operation, PowerMode? Mode = null, ModeSettings? Settings = null,
    AppRule[]? Rules = null, BehaviorSettings? Behavior = null, bool Sensors = false,
    // CPU readings only, without any Lenovo call. Used for background recording.
    bool CpuSensors = false);

public sealed record Telemetry(int? CpuTemperatureC = null, int? CpuWatts = null, int? CpuMhz = null,
    bool? NvidiaActive = null, int? GpuTemperatureC = null, int? VramTemperatureC = null, int? GpuWatts = null,
    int? Fan1Rpm = null, int? Fan2Rpm = null, int? GpuMhz = null)
{
    // Keeps the firmware RTX temperature when NVML gives none.
    public Telemetry WithGpu(bool? active, Func<(int? Gpu, int? Memory, int? Power, int? Mhz)> read)
    {
        var (gpu, memory, power, mhz) = active == true ? read() : (null, null, active == false ? 0 : (int?)null, null);
        return this with
        {
            NvidiaActive = active,
            GpuTemperatureC = gpu ?? GpuTemperatureC,
            VramTemperatureC = memory,
            GpuWatts = power,
            GpuMhz = mhz
        };
    }
}

public sealed record Status(Configuration Config, ModeDecision Decision, bool OnBattery,
    string[] Running, Telemetry? Sensors, bool Simulated, string? Warning = null);
public sealed record Reply(Status? State = null, string? Error = null);

public static class GpuTokens
{
    public static string? Merge(string? previous, GpuPreference preference)
    {
        if (preference == GpuPreference.Unchanged) return previous;
        var other = (previous ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => !token.TrimStart().StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase));
        return string.Join(';', other.Append($"GpuPreference={(int)preference}")) + ";";
    }
}
