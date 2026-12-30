using System.Text.Json;
using PowerModes.Core;
using PowerModes.Service;
using static PowerModes.Core.PowerMode;

namespace PowerModes.Tests;

public sealed class ControllerTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"pm-{Guid.NewGuid():N}.json");
    private readonly SimulatedModeApplier _applier = new();
    private Controller _app;
    private EnvironmentState _env = new(false, [], "boot-1");
    private int _reads;
    private long _now;
    private const string Editor = @"D:\Apps\Editor.exe";
    private const string Renderer = @"E:\Apps\Renderer.exe";
    public ControllerTests() => _app = new(_file, _applier, true);

    private Task<Status> Tick(Request? request = null) => _app.UpdateAsync(request, _env,
        () => { _reads++; return new(48, 10, 2400); }, _now);
    private Task<Status> Pick(PowerMode mode) => Tick(new("setMode", mode));
    public void Dispose()
    {
        File.Delete(_file);
        File.Delete(_file + ".tmp");
    }

    [Fact]
    public async Task Rule_highest_then_override_survives_restart_and_new_processes_until_last_exit()
    {
        await Pick(Light);
        await Tick(new("saveRules", Rules: [
            new("Editor", null, Medium, GpuPreference.Integrated, "Editor.exe"),
            new("Renderer", Renderer, Game, GpuPreference.Nvidia),
            new("Viewer", null, Medium, GpuPreference.Unchanged, "Viewer.exe")
        ]));
        _env = _env with { Paths = [Editor, Renderer] };
        var state = await Tick();
        Assert.Equal(Game, state.Decision.EffectiveMode);
        Assert.Contains("Renderer.exe", state.Decision.Reason);
        Assert.Contains(state.Config.Rules, r => r.Name == "Editor" && r.ExecutablePath == Editor);
        Assert.Equal(Idle, (await Pick(Idle)).Decision.EffectiveMode);
        _app = new(_file, _applier, true);
        _env = _env with { Paths = [Editor, "Viewer.exe"] };
        Assert.Equal(Idle, (await Tick()).Decision.EffectiveMode);
        _env = _env with { Paths = ["Viewer.exe"] };
        Assert.Equal(Idle, (await Tick()).Decision.EffectiveMode);
        _env = _env with { Paths = [] };
        Assert.Equal(Light, (await Tick()).Decision.EffectiveMode);
    }

    [Fact]
    public async Task Manual_max_override_on_battery_does_not_replace_the_pre_rule_manual_mode()
    {
        await Pick(Light);
        await Tick(new("saveRules", Rules: [new("Editor", Editor, Medium, GpuPreference.Unchanged)]));
        _env = _env with { Paths = [Editor] };
        Assert.Equal(Max, (await Pick(Max)).Decision.EffectiveMode);
        _env = _env with { OnBattery = true };
        Assert.Equal(Game, (await Tick()).Decision.EffectiveMode);
        _env = _env with { OnBattery = false };
        Assert.Equal(Game, (await Tick()).Decision.EffectiveMode);
        _env = _env with { Paths = [] };
        Assert.Equal(Light, (await Tick()).Decision.EffectiveMode);
    }

    [Fact]
    public async Task Rule_max_is_capped_only_on_battery_and_custom_exclusions_apply()
    {
        await Pick(Light);
        await Tick(new("saveRules", Rules: [new("Game", Renderer, Max, GpuPreference.Nvidia)]));
        await Tick(new("saveModeSettings", Game, ModeSettings.Defaults[Game] with { AllowedOnBattery = false }));
        _env = _env with { OnBattery = true, Paths = [Renderer] };
        Assert.Equal(Medium, (await Tick()).Decision.EffectiveMode);
        await Assert.ThrowsAsync<ArgumentException>(() => Pick(Game));
        await Assert.ThrowsAsync<ArgumentException>(() => Pick(Max));
        Assert.Equal(Light, (await Tick()).Decision.ManualMode);
        _env = _env with { OnBattery = false };
        Assert.Equal(Max, (await Tick()).Decision.EffectiveMode);
        Assert.Equal(Idle, (await Tick(new("next"))).Decision.EffectiveMode);
    }

    [Fact]
    public async Task Invalid_changes_are_rejected_before_persistence_and_application()
    {
        await Pick(Game);
        var previous = File.ReadAllText(_file);
        var plan = ModeSettings.Defaults[Game];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Tick(new("saveModeSettings", Game, plan with { TemperatureLimitC = 85 })));
        await Assert.ThrowsAsync<ArgumentException>(() => Tick(new("saveRules", Rules: [new("bad", @"\\server\test.exe", Max, GpuPreference.Nvidia)])));
        await Assert.ThrowsAsync<ArgumentException>(() => Tick(new("saveBehavior", Behavior: new(true, (PowerMode)20, true))));
        await Assert.ThrowsAsync<ArgumentException>(() => Tick(new("saveBehavior", Behavior: new(true, Game, true, new(0, 192)))));
        await Assert.ThrowsAsync<ArgumentException>(() => Pick((PowerMode)55));
        await Assert.ThrowsAsync<ArgumentException>(() => Tick(new("launch")));
        Assert.Equal(previous, File.ReadAllText(_file));
        Assert.Single(_applier.Plans);
    }

    [Fact]
    public async Task Active_edit_and_reset_are_immediate_without_overwriting_other_profiles()
    {
        await Pick(Light);
        var medium = ModeSettings.Defaults[Medium] with { SustainedWatts = 30 };
        await Tick(new("saveModeSettings", Medium, medium));
        Assert.Single(_applier.Plans);
        await Tick(new("saveModeSettings", Light, ModeSettings.Defaults[Light] with { TemperatureLimitC = 55 }));
        Assert.Equal(55, _applier.Plans.Last().Settings.TemperatureLimitC);
        await Tick(new("resetMode", Light));
        Assert.Equal(3, _applier.Plans.Count);
        Assert.Equal(60, _applier.Plans.Last().Settings.TemperatureLimitC);
        Assert.Equal(medium, Storage.Load(_file)!.Config.Modes[Medium]);
    }

    [Fact]
    public async Task Enforcement_interval_resume_and_external_reset()
    {
        await Pick(Medium);
        _now = 9_999;
        await Tick();
        Assert.Single(_applier.Plans);
        _now = 10_000;
        await Tick();
        _env = _env with { Reset = 1 };
        await Tick();
        _env = _env with { Resume = 1 };
        await Tick();
        Assert.Equal(4, _applier.Plans.Count);
        Assert.All(_applier.Plans, p => Assert.Equal(Medium, p.Mode));
    }

    [Fact]
    public async Task Boot_respects_autostart_disabled_until_tray_connects()
    {
        var behavior = new BehaviorSettings(false, Light, false, new(6, 65));
        await Tick(new("saveBehavior", Behavior: behavior));
        await Pick(Max);
        _env = _env with { Boot = "hybrid-2" };
        var count = _applier.Plans.Count;
        Assert.Equal(Light, (await Tick()).Decision.EffectiveMode);
        _app = new(_file, _applier, true);
        await Tick();
        Assert.Equal(count, _applier.Plans.Count);
        Assert.Equal(behavior, (await Tick(new("status"))).Config.Behavior);
        Assert.Equal(count + 1, _applier.Plans.Count);
    }

    [Fact]
    public async Task Closed_panels_do_not_read_sensors_and_sleeping_gpu_never_calls_provider()
    {
        await Tick();
        await Tick(new("status"));
        await Pick(Max);
        Assert.Equal(0, _reads);
        var visible = await Tick(new("status", Sensors: true));
        Assert.Equal(1, _reads);
        var background = await Tick(new("status", CpuSensors: true));
        Assert.Equal(2, _reads);
        Assert.NotNull(background.Sensors);
        var asleep = visible.Sensors!.WithGpu(false, () => throw new InvalidOperationException());
        Assert.Null(asleep.GpuMhz);
        Assert.Null(visible.Sensors.WithGpu(null, () => throw new InvalidOperationException()).GpuMhz);
        Assert.Null(asleep.GpuTemperatureC);
        Assert.Equal(0, asleep.GpuWatts);
        var busy = asleep.WithGpu(true, () => (64, null, 99, 2100));
        Assert.Equal(64, busy.GpuTemperatureC);
        Assert.Equal(99, busy.GpuWatts);
        Assert.Equal(2100, busy.GpuMhz);
        Assert.Null(busy.WithGpu(false, () => throw new InvalidOperationException()).GpuMhz);
        Assert.Null(busy.VramTemperatureC);
    }

    [Fact]
    public void Per_app_preferences_preserve_other_settings()
    {
        Assert.Equal("Other=3;GpuPreference=2;", GpuTokens.Merge("GpuPreference=1;Other=3;", GpuPreference.Nvidia));
        Assert.Equal("Token=1;", GpuTokens.Merge("Token=1;", GpuPreference.Unchanged));
        Assert.Null(GpuTokens.Merge(null, GpuPreference.Unchanged));
    }

    [Fact]
    public async Task Only_saved_rules_affect_modes_and_deleting_the_last_rule_survives_restart()
    {
        var fresh = Configuration.Fresh();
        fresh.Validate();
        Assert.Empty(fresh.Rules);
        Assert.Empty(AppRuleMatcher.ProcessNames(fresh.Rules));
        _env = _env with { Paths = [Renderer] };
        Assert.Equal(Medium, (await Pick(Medium)).Decision.EffectiveMode);
        Assert.Empty((await Tick()).Running);

        AppRule rule = new("My app", Renderer, Game, GpuPreference.Nvidia);
        var started = await Tick(new("saveRules", Rules: [rule]));
        Assert.Equal(Game, started.Decision.EffectiveMode);
        Assert.Contains(Renderer, started.Running);
        _app = new(_file, _applier, true);
        Assert.Equal(rule, Assert.Single((await Tick()).Config.Rules));
        Assert.Equal(Game, (await Tick()).Decision.EffectiveMode);
        Assert.Equal(Light, (await Tick(new("saveRules", Rules: [rule with { Mode = Light }]))).Decision.EffectiveMode);

        var cleared = await Tick(new("saveRules", Rules: []));
        Assert.Empty(cleared.Running);
        Assert.Equal(Medium, cleared.Decision.EffectiveMode);
        _app = new(_file, _applier, true);
        Assert.Empty((await Tick()).Config.Rules);
        Assert.Equal(Medium, (await Tick()).Decision.EffectiveMode);
    }

    [Fact]
    public async Task Same_filename_in_different_folders_follows_the_configured_paths()
    {
        const string other = @"E:\Other\Editor.exe";
        AppRule first = new("First", Editor, Medium, GpuPreference.Integrated);
        AppRule second = new("Second", other, Game, GpuPreference.Nvidia);
        await Tick(new("saveRules", Rules: [first, second]));
        _env = _env with { Paths = [Editor, other] };
        Assert.Equal(Game, (await Tick()).Decision.EffectiveMode);
        _env = _env with { Paths = [Editor] };
        Assert.Equal(Medium, (await Tick()).Decision.EffectiveMode);
        _env = _env with { Paths = [other] };
        Assert.Equal(Idle, (await Tick(new("saveRules", Rules: [first]))).Decision.EffectiveMode);
    }

    [Fact]
    public async Task Older_filename_rules_are_loaded_from_settings_and_learn_the_actual_path()
    {
        AppRule pending = new("Unrelated display name", null, Medium, GpuPreference.Unchanged, "editor.exe");
        await Tick(new("saveRules", Rules: [pending]));
        _app = new(_file, _applier, true);
        var config = (await Tick()).Config;
        Assert.Equal(pending, Assert.Single(config.Rules));
        Assert.True(AppRuleMatcher.ProcessNames(config.Rules).SetEquals(["Editor.exe"]));
        _env = _env with { Paths = [Editor] };
        Assert.Equal(Medium, (await Tick()).Decision.EffectiveMode);
        var saved = Assert.Single(Storage.Load(_file)!.Config.Rules);
        Assert.Equal(pending with { ExecutablePath = Editor, MatchByName = true }, saved);
        _app = new(_file, _applier, true);
        _env = _env with { Paths = [@"D:\Apps\Alternative\Editor.exe"] };
        Assert.Equal(Medium, (await Tick()).Decision.EffectiveMode);
        Assert.Equal(Idle, (await Tick(new("saveRules", Rules: [saved with { MatchByName = false }]))).Decision.EffectiveMode);
    }

    [Fact]
    public void Exact_path_wins_and_unreadable_ambiguous_paths_do_not_guess()
    {
        AppRule first = new("A", @"D:\Games\game.exe", Medium, GpuPreference.Integrated);
        AppRule second = new("B", @"E:\Games\game.exe", Max, GpuPreference.Nvidia);
        Assert.Equal(first, AppRuleMatcher.MatchOne([first, second], @"d:\games\GAME.exe"));
        Assert.Equal(first, AppRuleMatcher.MatchOne([first], "GAME.exe"));
        Assert.Null(AppRuleMatcher.MatchOne([first, second], "game.exe"));
    }

    [Fact]
    public async Task Protocol_rejects_unknown_payloads_and_real_adapters_are_gated()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Request>("""{"operation":"setMode","command":"unexpected"}""", Protocol.Json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Request>("""{"operation":"saveModeSettings","settings":{}}""", Protocol.Json));
        var request = JsonSerializer.Deserialize<Request>("""{"operation":"setMode","mode":"Game"}""", Protocol.Json);
        var reply = new Reply(await Tick(request));
        var result = JsonSerializer.Deserialize<Reply>(JsonSerializer.Serialize(reply, Protocol.Json), Protocol.Json);
        Assert.True(result!.State!.Simulated);
        var power = new PowerCfgAdapter(_file, true);
        var uxtu = new UxtuCliAdapter(power, true);
        var plan = ModeEngine.BuildPlan(Game, ModeSettings.Defaults[Game]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => uxtu.ApplyAsync(plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => power.ApplyAsync(plan));
    }

    [Theory]
    [InlineData(39, 20, 25, 0)]
    [InlineData(60, 4, 25, 0)]
    [InlineData(60, 25, 20, 0)]
    [InlineData(60, 25, 66, 0)]
    [InlineData(60, 25, 25, 799)]
    [InlineData(60, 25, 25, 5401)]
    public void Numeric_limits(int temp, int sustained, int peak, int frequency)
    {
        var value = new ModeSettings(temp, sustained, peak, false, frequency, true);
        Assert.Throws<ArgumentOutOfRangeException>(() => value.Validate(Medium));
    }
}
