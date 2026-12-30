namespace PowerModes.Core;

using System.Text.Json.Serialization;

public enum PowerMode { Idle, Light, Medium, Game, Max }
public enum GpuPreference { Unchanged, Integrated, Nvidia }

public sealed record ModeSettings(
    int TemperatureLimitC,
    int SustainedWatts,
    int PeakWatts,
    bool BoostEnabled,
    int MaximumFrequencyMhz,
    bool AllowedOnBattery,
    FanMode Fan = FanMode.Auto,
    int[]? FanCurve = null,
    int GpuTemperatureLimitC = 0)
{
    public static IReadOnlyDictionary<PowerMode, ModeSettings> Defaults { get; } = new Dictionary<PowerMode, ModeSettings>
    {
        [PowerMode.Idle] = new(60, 10, 10, false, 2400, true),
        [PowerMode.Light] = new(60, 15, 15, false, 0, true),
        [PowerMode.Medium] = new(80, 25, 30, false, 0, true),
        [PowerMode.Game] = new(80, 45, 55, false, 0, true),
        [PowerMode.Max] = new(80, 45, 55, true, 0, false)
    };

    public void Validate(PowerMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (TemperatureLimitC is < 40 or > 80) throw new ArgumentOutOfRangeException(nameof(TemperatureLimitC));
        if (SustainedWatts is < 5 or > 65 || PeakWatts is < 5 or > 65 || SustainedWatts > PeakWatts)
            throw new ArgumentOutOfRangeException(nameof(SustainedWatts));
        if (MaximumFrequencyMhz != 0 && MaximumFrequencyMhz is < 800 or > 5400)
            throw new ArgumentOutOfRangeException(nameof(MaximumFrequencyMhz));
        if ((mode == PowerMode.Max && AllowedOnBattery) || (mode == PowerMode.Idle && !AllowedOnBattery))
            throw new ArgumentException("От батареи «Простой» доступен всегда, а «Максимальный» недоступен.");
        Core.FanCurve.Validate(Fan, FanCurve);
        if (GpuTemperatureLimitC != 0 && (!mode.UsesRtx() || GpuTemperatureLimitC is < 75 or > 87))
            throw new ArgumentOutOfRangeException(nameof(GpuTemperatureLimitC));
    }

    // The generated record equality compares the curve array by reference.
    public bool HasSameCooling(ModeSettings other) => Fan == other.Fan
        && GpuTemperatureLimitC == other.GpuTemperatureLimitC && Core.FanCurve.Same(FanCurve, other.FanCurve);
}

public sealed record AppRule(string Name, string? ExecutablePath, PowerMode Mode, GpuPreference Gpu, string? ImageName = null)
{
    // Preserve name matching after learning a path for the GPU preference.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MatchByName { get; init; }
    public string? FileName => Path.GetFileName(ExecutablePath) ?? ImageName;
}
public sealed record ModeDecision(PowerMode ManualMode, PowerMode EffectiveMode, string Reason);
public sealed record ApplyPlan(PowerMode Mode, ModeSettings Settings, IReadOnlyList<string> UxtuArguments,
    int BoostMode, int Epp, int MaximumFrequencyMhz);

public interface IModeApplier
{
    Task ApplyAsync(ApplyPlan plan, CancellationToken cancellationToken = default);
}

public sealed class SimulatedModeApplier : IModeApplier
{
    public List<ApplyPlan> Plans { get; } = [];

    public Task ApplyAsync(ApplyPlan plan, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Plans.Count == 100) Plans.RemoveAt(0);
        Plans.Add(plan);
        return Task.CompletedTask;
    }
}

public static class AppRuleMatcher
{
    public static HashSet<string> ProcessNames(IEnumerable<AppRule> rules) =>
        rules.Select(rule => rule.FileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<AppRule> Match(IEnumerable<AppRule> rules, IEnumerable<string> runningPaths)
    {
        var candidates = rules.ToArray();
        return runningPaths.Select(path => MatchOne(candidates, path)).OfType<AppRule>().Distinct().ToArray();
    }

    public static AppRule? MatchOne(IReadOnlyList<AppRule> rules, string processPath)
    {
        const StringComparison compare = StringComparison.OrdinalIgnoreCase;
        if (string.IsNullOrWhiteSpace(processPath)) return null;
        if (rules.FirstOrDefault(r => string.Equals(r.ExecutablePath, processPath, compare)) is { } exact) return exact;
        var file = Path.GetFileName(processPath);
        // An explicit path must not match another installation with the same file name.
        // Older settings can contain a file name alone until the service learns its path.
        var nameOnly = string.Equals(file, processPath, compare);
        var matches = rules.Where(r => (nameOnly || r.ExecutablePath == null || r.MatchByName) &&
            string.Equals(r.FileName, file, compare)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}

public sealed class ModeSession
{
    private readonly Dictionary<string, PowerMode> _activeRules = new(StringComparer.OrdinalIgnoreCase);
    private PowerMode? _override;
    private bool _batteryFallback;

    public PowerMode ManualMode { get; private set; } = PowerMode.Idle;
    public PowerMode? TemporaryOverride => _override;

    public void Restore(PowerMode manualMode, PowerMode? temporaryOverride = null)
    {
        ManualMode = manualMode;
        _override = temporaryOverride;
        _batteryFallback = false;
        _activeRules.Clear();
    }

    public void OnBoot(PowerMode bootMode) => Restore(bootMode);

    public void SetManual(PowerMode mode)
    {
        _batteryFallback = false;
        if (_activeRules.Count == 0)
        {
            ManualMode = mode;
            return;
        }
        _override = mode;
    }

    public ModeDecision UpdateRuleProcesses(IEnumerable<KeyValuePair<string, PowerMode>> runningRuleInstances,
        bool onBattery, IReadOnlyDictionary<PowerMode, ModeSettings> settings)
    {
        _activeRules.Clear();
        foreach (var rule in runningRuleInstances) _activeRules[rule.Key] = rule.Value;
        if (_activeRules.Count == 0 && _override.HasValue)
        {
            _override = null;
            _batteryFallback = false;
        }
        return Evaluate(onBattery, settings);
    }

    public ModeDecision SetBattery(bool onBattery, IReadOnlyDictionary<PowerMode, ModeSettings> settings)
    {
        if (!onBattery) _batteryFallback = false;
        if (onBattery && (_override ?? ManualMode) == PowerMode.Max)
        {
            _batteryFallback = true;
            if (_override.HasValue) _override = PowerMode.Game;
            else ManualMode = PowerMode.Game;
        }
        return Evaluate(onBattery, settings);
    }

    public ModeDecision Evaluate(bool onBattery, IReadOnlyDictionary<PowerMode, ModeSettings> settings)
    {
        var ruleModes = _activeRules.Values.ToArray();
        var decision = ModeEngine.Resolve(ManualMode, ruleModes, onBattery, settings, _override);
        return onBattery && _batteryFallback && (_override.HasValue || ruleModes.Length == 0)
            ? decision with { Reason = "Ограничение от батареи" } : decision;
    }
}

public static class ModeEngine
{
    public static bool UsesRtx(this PowerMode mode) => mode is PowerMode.Game or PowerMode.Max;

    public static ModeDecision Resolve(PowerMode manual, IReadOnlyCollection<PowerMode> activeRules,
        bool onBattery, IReadOnlyDictionary<PowerMode, ModeSettings> settings,
        PowerMode? temporaryOverride = null)
    {
        var candidate = temporaryOverride ?? (activeRules.Count == 0 ? manual : activeRules.Max());
        var reason = temporaryOverride.HasValue ? "Временный выбор пользователя" :
            activeRules.Count == 0 ? "Выбран вручную" : "Правило приложения";
        if (onBattery && !settings[candidate].AllowedOnBattery)
        {
            candidate = Enum.GetValues<PowerMode>().Where(mode => mode < candidate && settings[mode].AllowedOnBattery).DefaultIfEmpty(PowerMode.Idle).Max();
            reason = "Ограничение от батареи";
        }
        return new(manual, candidate, reason);
    }

    public static bool CanSelect(PowerMode mode, bool onBattery, IReadOnlyDictionary<PowerMode, ModeSettings> settings) =>
        !onBattery || settings[mode].AllowedOnBattery;

    public static PowerMode Next(PowerMode current, bool onBattery, IReadOnlyDictionary<PowerMode, ModeSettings> settings)
    {
        for (var offset = 1; offset <= Enum.GetValues<PowerMode>().Length; offset++)
        {
            var next = (PowerMode)(((int)current + offset) % Enum.GetValues<PowerMode>().Length);
            if (CanSelect(next, onBattery, settings)) return next;
        }
        return PowerMode.Idle;
    }

    public static ApplyPlan BuildPlan(PowerMode mode, ModeSettings settings)
    {
        settings.Validate(mode);
        var args = new List<string>
        {
            $"--tctl-temp={settings.TemperatureLimitC}", $"--cHTC-temp={settings.TemperatureLimitC}",
            $"--stapm-limit={settings.SustainedWatts * 1000}", $"--slow-limit={settings.SustainedWatts * 1000}",
            $"--fast-limit={settings.PeakWatts * 1000}", "--stapm-time=64", "--slow-time=128", "--apu-skin-temp=60"
        };
        if (mode is PowerMode.Game or PowerMode.Max)
        {
            // UXTU 26.4 CLI omits --vrmgfx-current even when the GUI saves it in a preset.
            args.AddRange(["--vrm-current=180000", "--vrmmax-current=180000", "--vrmsoc-current=180000", "--vrmsocmax-current=180000"]);
        }
        return new(mode, settings, args, settings.BoostEnabled ? 4 : 0,
            mode switch { PowerMode.Idle => 90, PowerMode.Light => 80, PowerMode.Medium => 60, PowerMode.Game => 50, _ => 33 },
            settings.MaximumFrequencyMhz);
    }
}
