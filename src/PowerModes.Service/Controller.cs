using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using PowerModes.Core;

namespace PowerModes.Service;

public sealed record EnvironmentState(bool OnBattery, string[] Paths, string Boot, int Resume = 0,
    int Reset = 0, PowerMode[]? ActiveModes = null, int FnQ = 0);

public sealed record StoredState(Configuration Config, PowerMode Manual, PowerMode? Temporary, string Boot, bool Enabled);

public static class Storage
{
    public static void Save<T>(string path, T state)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Protocol.Json));
        File.Move(temp, path, true);
    }

    // Returns only when both the content and the rename are on disk, so the file survives a power loss.
    internal static void SaveDurably<T>(string path, T state)
    {
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, state, Protocol.Json);
            stream.Flush(flushToDisk: true);
        }
        if (!MoveFileExW(temp, path, MoveReplaceExisting | MoveWriteThrough)) throw new Win32Exception();
    }

    private const uint MoveReplaceExisting = 0x1;
    private const uint MoveWriteThrough = 0x8;

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileExW(string source, string target, uint flags);

    public static StoredState? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var saved = JsonSerializer.Deserialize<StoredState>(File.ReadAllText(path), Protocol.Json);
        if (saved?.Config is null || !Enum.IsDefined(saved.Manual) ||
            saved.Temporary is { } mode && !Enum.IsDefined(mode)) throw new JsonException();
        saved.Config.Validate();
        return saved;
    }
}

public sealed class Controller
{
    private readonly IModeApplier _applier;
    private readonly ModeSession _session = new();
    private readonly string _path;
    private readonly bool _simulated;
    private readonly GamingGraphics? _graphics;
    private readonly IFanHardware _fans;
    private readonly Cooling _cooling;
    private StoredState? _saved;
    private string? _startupError;
    private string? _applyError;
    private (PowerMode Mode, ModeSettings Profile, bool Battery, int Resume, int Reset)? _applied;
    private long _lastAttempt;
    private bool _enabled;
    private string _boot = "";
    public Configuration Config { get; private set; }

    public Controller(string path, IModeApplier applier, bool simulated)
        : this(path, applier, simulated, simulated ? null : new LegionGraphics()) { }

    private Controller(string path, IModeApplier applier, bool simulated, LegionGraphics? graphics)
        : this(path, applier, simulated, graphics == null ? new SimulatedFans() : new LegionFans(graphics), graphics) { }

    internal Controller(string path, IModeApplier applier, bool simulated, IFanHardware fans, IGraphicsHardware? graphics)
    {
        _path = path;
        _applier = applier;
        _simulated = simulated;
        var folder = Path.GetDirectoryName(path)!;
        _fans = fans;
        _cooling = new(fans, Path.Combine(folder, "lenovo-restore.json"));
        if (graphics != null) _graphics = new(graphics, Path.Combine(folder, "graphics-restore.json"));
        try { _saved = Storage.Load(path); }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            File.Move(path, path + $".{DateTime.UtcNow.Ticks}.bad");
            _startupError = "Файл настроек повреждён. Копия сохранена, загружены исходные параметры.";
        }
        Config = _saved?.Config ?? Configuration.Fresh();
        if (_saved is not null)
        {
            _session.Restore(_saved.Manual, _saved.Temporary);
            _boot = _saved.Boot;
            _enabled = _saved.Enabled;
        }
    }

    internal void ReleaseHardware()
    {
        _cooling.ReleaseOnStop();
        _graphics?.ReleaseIdle();
    }

    // Called serially by one worker for ticks and requests, including when the tray has exited.
    public async Task<Status> UpdateAsync(Request? request, EnvironmentState env, Func<Telemetry> readSensors,
        long now, CancellationToken cancellationToken = default)
    {
        var isNewBoot = env.Boot != _boot;
        if (isNewBoot)
        {
            _session.OnBoot(Config.Behavior.ModeAfterBoot);
            _boot = env.Boot;
            _enabled = Config.Behavior.StartWithWindows;
            _applied = null;
        }

        var before = Config;
        if (request is not null)
        {
            var candidate = Edit(request);
            if (candidate != Config) candidate.Validate();
            Config = candidate;
        }

        var rules = Config.Rules;
        foreach (var path in env.Paths)
        {
            if (!Configuration.IsLocalExecutable(path)) continue;
            var match = AppRuleMatcher.MatchOne(rules, path);
            if (match is { ExecutablePath: null })
            {
                var updated = (AppRule[])rules.Clone();
                updated[Array.IndexOf(rules, match)] = match with { ExecutablePath = path, MatchByName = true };
                rules = updated;
            }
        }
        if (rules != Config.Rules) Config = Config with { Rules = rules };
        var running = AppRuleMatcher.Match(rules, env.Paths);
        var active = running.Select(r => KeyValuePair.Create(r.ExecutablePath ?? r.Name, r.Mode))
            .Concat((env.ActiveModes ?? []).Where(Enum.IsDefined).Select((m, i) => KeyValuePair.Create($"#{i}", m)));
        _session.UpdateRuleProcesses(active, env.OnBattery, Config.Modes);
        var decision = _session.SetBattery(env.OnBattery, Config.Modes);
        var isSelection = request?.Operation is "setMode" or "next";
        if (isSelection)
        {
            var mode = request!.Operation == "next" ? ModeEngine.Next(decision.EffectiveMode, env.OnBattery, Config.Modes) : RequireMode(request);
            if (!ModeEngine.CanSelect(mode, env.OnBattery, Config.Modes))
                throw new ArgumentException("Этот режим недоступен при работе от батареи.");
            _session.SetManual(mode);
            decision = _session.Evaluate(env.OnBattery, Config.Modes);
        }
        if (request is not null) _enabled = true;
        var winner = running.FirstOrDefault(r => r.Mode == decision.EffectiveMode);
        if (decision.Reason == "Правило приложения" && winner is not null)
            decision = decision with { Reason = $"из-за {winner.FileName ?? winner.Name}" };

        var state = new StoredState(Config, _session.ManualMode, _session.TemporaryOverride, _boot, _enabled);
        if (state != _saved)
        {
            try { Storage.Save(_path, state); }
            catch
            {
                Config = before;
                _session.Restore(_saved?.Manual ?? before.Behavior.ModeAfterBoot, _saved?.Temporary);
                _boot = _saved?.Boot ?? "";
                _enabled = _saved?.Enabled ?? false;
                throw;
            }
            _saved = state;
        }

        var target = (decision.EffectiveMode, Config.Modes[decision.EffectiveMode], env.OnBattery, env.Resume, env.Reset);
        if (_fans is SimulatedFans preview) preview.PressFnQ(env.FnQ);
        // Runs before graphics. Its NVIDIA notifications must not disturb the wait for RTX sleep.
        _cooling.Update(new(decision.EffectiveMode, target.Item2, env.OnBattery, env.Resume, _enabled, isSelection, isNewBoot), now);
        var graphicsWarning = _enabled ? _graphics?.Update(decision.EffectiveMode, env.Resume, env.OnBattery, now) : null;
        if (_enabled && (_applied != target || _cooling.ModeWritten || now - _lastAttempt >= 10_000))
        {
            _lastAttempt = now;
            _applied = target;
            var plan = ModeEngine.BuildPlan(decision.EffectiveMode, target.Item2);
            try
            {
                await _applier.ApplyAsync(plan, cancellationToken);
                _applyError = null;
                if (_simulated) Console.WriteLine($"SIMULATED {plan.Mode} {string.Join(' ', plan.UxtuArguments)} boost={plan.BoostMode} EPP={plan.Epp} maxMHz={plan.MaximumFrequencyMhz}");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _applyError = "Лимиты не подтверждены. " + ex.Message;
            }
        }
        // Fan readings go through Lenovo WMI, so background recording asks for the CPU alone.
        var sensors = request switch
        {
            { Sensors: true } => _cooling.AddReadings(readSensors(), decision.EffectiveMode),
            { CpuSensors: true } => readSensors(),
            _ => null
        };
        return new(Config, decision, env.OnBattery, running.Select(r => r.ExecutablePath ?? r.Name).ToArray(),
            sensors, _simulated, _applyError ?? _cooling.Warning ?? graphicsWarning ?? _cooling.Notice ?? _startupError);
    }

    private static PowerMode RequireMode(Request request) => request.Mode is { } mode && Enum.IsDefined(mode)
        ? mode : throw new ArgumentException("Неизвестный режим.");

    private Configuration Edit(Request request)
    {
        switch (request.Operation)
        {
            case "status" or "next" or "setMode":
                if (request.Operation == "setMode") RequireMode(request);
                return Config;
            case "saveModeSettings" when request.Settings != null:
            case "resetMode":
                var mode = RequireMode(request);
                var value = request.Operation == "resetMode" ? ModeSettings.Defaults[mode] : request.Settings!;
                value.Validate(mode);
                return Config with { Modes = new Dictionary<PowerMode, ModeSettings>(Config.Modes) { [mode] = value } };
            case "saveRules" when request.Rules != null: return Config with { Rules = request.Rules };
            case "saveBehavior" when request.Behavior != null: return Config with { Behavior = request.Behavior };
            default: throw new ArgumentException("Неизвестная команда или пропущены параметры.");
        }
    }
}
