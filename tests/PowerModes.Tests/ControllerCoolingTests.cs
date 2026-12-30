using PowerModes.Core;
using PowerModes.Service;
using PowerModes.Tray;
using static PowerModes.Core.PowerMode;

namespace PowerModes.Tests;

// The cooling step inside the service controller, with fake fans, fake graphics and no real waits.
public sealed class ControllerCoolingTests : IDisposable
{
    private const string Renderer = @"E:\Apps\Renderer.exe";
    private static readonly int[] Raised = [1, 2, 3, 4, 5, 6, 8, 9, 10, 10];
    private static readonly ModeSettings Curved = Curve(Game);

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("PowerModes-control-");
    private readonly FakeFans _fans = new();
    private readonly Applier _applier = new();
    private Controller _app;
    private EnvironmentState _env = new(false, [], "boot-1");
    private long _now;

    public ControllerCoolingTests() => _app = Create();

    private string Backup => Path.Combine(_folder.FullName, "lenovo-restore.json");
    private string SettingsFile => Path.Combine(_folder.FullName, "settings.json");
    public void Dispose() => _folder.Delete(true);

    private Controller Create(IGraphicsHardware? graphics = null) => new(SettingsFile, _applier, true, _fans, graphics);

    private static ModeSettings Curve(PowerMode mode) =>
        ModeSettings.Defaults[mode] with { Fan = FanMode.Custom, FanCurve = [.. Raised] };

    private static string Text(string key) => Locale.Neutral(key);

    private Task<Status> Tick(Request? request = null) =>
        _app.UpdateAsync(request, _env, () => new(48, 10, 2400), _now);

    private Task<Status> Save(PowerMode mode, ModeSettings settings) => Tick(new("saveModeSettings", mode, settings));
    private Task<Status> Pick(PowerMode mode) => Tick(new("setMode", mode));

    private async Task<Status> Run(int seconds)
    {
        var status = await Tick();
        for (var i = 0; i < seconds; i++)
        {
            _now += 1000;
            status = await Tick();
        }
        return status;
    }

    private async Task Yield()
    {
        await Save(Game, Curved);
        await Pick(Game);
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Assert.Equal(Text(nameof(Strings.FanYielded)), (await Run(10)).Warning);
        _fans.Forget();
    }

    private void AssertEntered()
    {
        Assert.Equal("mode 255", _fans.Writes[0]);
        Assert.Contains("\"mode\":1", File.ReadAllText(Backup));
    }

    private sealed class Applier : IModeApplier
    {
        public List<PowerMode> Modes { get; } = [];
        public bool Fails;
        public Func<bool> IsCustomLive = () => false;
        public bool WasCustomLive;

        public Task ApplyAsync(ApplyPlan plan, CancellationToken cancellationToken = default)
        {
            Modes.Add(plan.Mode);
            WasCustomLive = IsCustomLive();
            return Fails ? throw new InvalidOperationException("UXTU не отвечает.") : Task.CompletedTask;
        }
    }

    // Always asks for a warning: the firmware mode is unknown and no adapter is present.
    private sealed class BrokenGraphics : IGraphicsHardware
    {
        public (bool Radeon, bool Rtx) Adapters() => (true, false);
        public GraphicsMode? ReadMode() => null;
        public void SetMode(GraphicsMode mode) { }
        public void NotifyPresence(bool present) { }
        public EjectResult TryEjectSleepingRtx() => EjectResult.Unavailable;
    }

    [Fact]
    public async Task Defaults_cause_no_fan_calls()
    {
        foreach (var mode in Enum.GetValues<PowerMode>()) await Pick(mode);
        _env = _env with { OnBattery = true, Resume = 1 };
        await Run(20);
        _env = _env with { OnBattery = false };
        await Run(20);
        _app.ReleaseHardware();
        Assert.Empty(_fans.Writes);
        Assert.Empty(_fans.Reads);
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public async Task Uxtu_plan_follows_every_lenovo_mode_write_in_the_same_tick()
    {
        await Pick(Game);
        _applier.IsCustomLive = () => _fans.Live == LenovoFirmware.Custom;
        _fans.Fails = call => call == "fullSpeed 0";
        await Save(Game, Curved);
        Assert.False(_applier.WasCustomLive);
        _fans.Fails = _ => false;
        // Move the ten second UXTU cycle away from the timed retry, so only the mode write can trigger the plan.
        await Run(5);
        _env = _env with { Reset = 1 };
        await Run(24);
        _applier.Modes.Clear();
        _now += 1000;
        await Tick();
        Assert.Equal([Game], _applier.Modes);
        Assert.True(_applier.WasCustomLive);
        _env = _env with { OnBattery = true };
        await Tick();
        Assert.Equal(2, _applier.Modes.Count);
        Assert.False(_applier.WasCustomLive);
    }

    [Fact]
    public async Task Cooling_failure_does_not_block_cpu_limits()
    {
        _fans.Fails = _ => true;
        await Save(Game, Curved);
        var status = await Pick(Game);
        Assert.Equal(Text(nameof(Strings.FanFailed)), status.Warning);
        Assert.Equal(Game, _applier.Modes.Last());
    }

    [Fact]
    public async Task Rejected_limit_changes_nothing()
    {
        await Pick(Medium);
        var before = File.ReadAllText(SettingsFile);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => Save(Medium, ModeSettings.Defaults[Medium] with { GpuTemperatureLimitC = 75 }));
        Assert.Equal(before, File.ReadAllText(SettingsFile));
        Assert.Empty(_fans.Writes);
    }

    [Fact]
    public async Task Stop_releases_fans_and_restart_recovers_while_not_enabled()
    {
        await Save(Game, Curved);
        await Tick(new("saveBehavior", Behavior: new(false, Game, true)));
        await Pick(Game);
        Assert.True(File.Exists(Backup));
        _app.ReleaseHardware();
        Assert.False(File.Exists(Backup));
        Assert.Equal(3u, _fans.Live);

        await Run(1);
        await Pick(Idle);
        await Pick(Game);
        Assert.True(File.Exists(Backup));
        var applied = _applier.Modes.Count;
        _app = Create();
        _env = _env with { Boot = "boot-2" };
        await Tick();
        Assert.False(File.Exists(Backup));
        Assert.Equal(3u, _fans.Live);
        Assert.Equal(applied, _applier.Modes.Count);
    }

    [Fact]
    public async Task Yielded_keeps_the_uxtu_cycle()
    {
        await Yield();
        _applier.Modes.Clear();
        var status = await Run(60);
        Assert.Equal(6, _applier.Modes.Count);
        Assert.Equal(Text(nameof(Strings.FanYielded)), status.Warning);
        Assert.Empty(_fans.Writes);
    }

    [Fact]
    public async Task Yielded_survives_other_saves_rejected_requests_and_battery()
    {
        await Yield();
        await Save(Game, Curved with { SustainedWatts = 40 });
        await Save(Game, Curved with { SustainedWatts = 40, FanCurve = [.. Raised] });
        await Save(Max, Curve(Max) with { GpuTemperatureLimitC = 80 });
        await Assert.ThrowsAsync<ArgumentException>(() => Pick((PowerMode)55));
        _env = _env with { OnBattery = true };
        Assert.Null((await Tick()).Warning);
        await Assert.ThrowsAsync<ArgumentException>(() => Pick(Max));
        _env = _env with { OnBattery = false, Resume = 1 };
        Assert.Equal(Text(nameof(Strings.FanYielded)), (await Run(30)).Warning);
        Assert.Empty(_fans.Writes);
    }

    [Fact]
    public async Task Yielded_survives_maximum_becoming_gaming_on_battery()
    {
        await Save(Game, Curved);
        await Save(Max, Curve(Max) with { GpuTemperatureLimitC = 80 });
        await Pick(Max);
        _fans.PressFnQ(LenovoFirmware.Quiet);
        await Run(10);
        _fans.Forget();
        _env = _env with { OnBattery = true };
        Assert.Equal(Game, (await Run(3)).Decision.EffectiveMode);
        _env = _env with { OnBattery = false };
        var status = await Run(20);
        Assert.Equal(Game, status.Decision.EffectiveMode);
        Assert.Equal(Text(nameof(Strings.FanYielded)), status.Warning);
        Assert.Empty(_fans.Writes);
    }

    [Fact]
    public async Task Yielded_ends_on_selecting_the_active_mode_or_the_next_one()
    {
        await Yield();
        Assert.Null((await Pick(Game)).Warning);
        AssertEntered();

        _fans.PressFnQ(LenovoFirmware.Quiet);
        await Save(Max, Curve(Max));
        await Run(10);
        _fans.Forget();
        Assert.Equal(Max, (await Tick(new("next"))).Decision.EffectiveMode);
        AssertEntered();
    }

    [Fact]
    public async Task Yielded_ends_when_a_rule_changes_the_mode()
    {
        await Tick(new("saveRules", Rules: [new("Renderer", Renderer, Game, GpuPreference.Unchanged)]));
        await Save(Medium, Curve(Medium));
        await Save(Game, Curved);
        await Pick(Medium);
        _fans.PressFnQ(LenovoFirmware.Quiet);
        await Run(10);
        _fans.Forget();
        _env = _env with { Paths = [Renderer] };
        Assert.Equal(Game, (await Tick()).Decision.EffectiveMode);
        AssertEntered();

        _fans.PressFnQ(LenovoFirmware.Quiet);
        await Run(10);
        _fans.Forget();
        _env = _env with { Paths = [] };
        Assert.Equal(Medium, (await Tick()).Decision.EffectiveMode);
        AssertEntered();
    }

    [Fact]
    public async Task Yielded_ends_on_a_new_boot()
    {
        await Tick(new("saveBehavior", Behavior: new(true, Game, true)));
        await Yield();
        _env = _env with { Boot = "boot-2" };
        Assert.Null((await Tick()).Warning);
        AssertEntered();
    }

    [Fact]
    public async Task Resetting_the_active_mode_ends_yielded_without_control()
    {
        await Yield();
        Assert.Null((await Tick(new("resetMode", Game))).Warning);
        await Run(20);
        Assert.Empty(_fans.Writes);
    }

    [Fact]
    public async Task Graphics_warning_hides_yielded_and_yielded_hides_the_startup_error()
    {
        File.WriteAllText(SettingsFile, "broken");
        _app = Create(new BrokenGraphics());
        await Save(Game, Curved);
        await Pick(Game);
        _fans.PressFnQ(LenovoFirmware.Quiet);
        var status = await Run(10);
        Assert.Equal(Text(nameof(Strings.HybridFailed)), status.Warning);

        File.WriteAllText(SettingsFile, "broken");
        _fans.PressFnQ(LenovoFirmware.Performance);
        _app = Create();
        Assert.Equal(Text(nameof(Strings.CorruptSettings)), (await Tick()).Warning);
        await Yield();
        _env = _env with { OnBattery = true };
        Assert.Equal(Text(nameof(Strings.CorruptSettings)), (await Tick()).Warning);
    }

    [Fact]
    public async Task Cpu_error_comes_before_cooling_and_cooling_before_graphics()
    {
        _app = Create(new BrokenGraphics());
        _fans.IsCustomRefused = true;
        await Save(Game, Curved);
        Assert.Equal(Text(nameof(Strings.FanAdapter)), (await Pick(Game)).Warning);
        _applier.Fails = true;
        Assert.StartsWith(Text(nameof(Strings.Unconfirmed)), (await Run(10)).Warning);
    }

    [Fact]
    public async Task Sensors_carry_fan_speed_and_the_firmware_rtx_temperature()
    {
        await Pick(Game);
        Assert.Null((await Tick(new("status"))).Sensors);
        Assert.Empty(_fans.Reads);
        var sensors = (await Tick(new("status", Sensors: true))).Sensors!;
        Assert.Equal((4400, 4300, 61), (sensors.Fan1Rpm, sensors.Fan2Rpm, sensors.GpuTemperatureC));
        await Pick(Medium);
        Assert.Null((await Tick(new("status", Sensors: true))).Sensors!.GpuTemperatureC);
    }

    [Fact]
    public async Task Background_sensors_make_no_lenovo_call()
    {
        await Pick(Game);
        var background = (await Tick(new("status", CpuSensors: true))).Sensors!;
        Assert.Equal(new(48, 10, 2400), background);
        Assert.Empty(_fans.Reads);
        var visible = (await Tick(new("status", Sensors: true))).Sensors;
        Assert.Equal(new(48, 10, 2400, GpuTemperatureC: 61, Fan1Rpm: 4400, Fan2Rpm: 4300), visible);
        Assert.Equal(visible, (await Tick(new("status", Sensors: true, CpuSensors: true))).Sensors);
    }

    [Fact]
    public async Task Preview_counter_simulates_fn_q()
    {
        _app = new(SettingsFile, _applier, true);
        _env = _env with { FnQ = 4 };
        await Save(Game, Curved);
        Assert.Null((await Pick(Game)).Warning);
        Assert.True(File.Exists(Backup));
        _env = _env with { FnQ = 5 };
        Assert.Equal(Text(nameof(Strings.FanYielded)), (await Run(10)).Warning);
        Assert.False(File.Exists(Backup));
        Assert.Null((await Pick(Game)).Warning);
        Assert.Contains("\"mode\":3", File.ReadAllText(Backup));
    }

    [Fact]
    public void Preview_readings_include_fan_speed()
    {
        Assert.Equal(2500, new PreviewState().Read().Fan1Rpm);
        Assert.Null(new PreviewState(Fan2Rpm: null).Read().Fan2Rpm);
    }
}
