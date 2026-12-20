using PowerModes.Core;
using PowerModes.Service;
using PowerModes.Tray;
using static PowerModes.Core.PowerMode;

namespace PowerModes.Tests;

public sealed class CoolingTests : IDisposable
{
    private const string DefaultCurve = "curve 1,2,3,4,5,6,7,8,9,10";
    private const string RaisedCurve = "curve 1,2,3,4,5,6,8,9,10,10";
    private static readonly int[] Raised = [1, 2, 3, 4, 5, 6, 8, 9, 10, 10];
    private static readonly ModeSettings Plain = ModeSettings.Defaults[Game];
    private static readonly ModeSettings Curved = Plain with { Fan = FanMode.Custom, FanCurve = Raised, GpuTemperatureLimitC = 75 };
    private static readonly ModeSettings FullSpeed = Curved with { Fan = FanMode.Maximum };
    private static readonly string[] EnterWrites =
        ["mode 255", "gpuTgp 90", "gpuBoost 25", "gpuTotal 45", "gpuDynamic 0", "gpuLimit 75", "fullSpeed 0", RaisedCurve];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("PowerModes-fans-");
    private readonly FakeFans _fans = new();
    private Cooling _cooling;
    private CoolingRequest _request = new(Game, Curved, false, 0);
    private long _now;

    public CoolingTests() => _cooling = Create();

    private string Backup => Path.Combine(_folder.FullName, "lenovo-restore.json");
    public void Dispose() => _folder.Delete(true);

    private Cooling Create() => new(_fans, Backup, _ => { });
    private static string Text(string key) => Locale.Neutral(key);

    private void Step(CoolingRequest? request = null)
    {
        _request = request ?? _request;
        _cooling.Update(_request, _now);
        _request = _request with { Selected = false, NewBoot = false };
    }

    // Ticks once a second, as the service does.
    private void Run(int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            _now += 1000;
            Step();
        }
    }

    private void Control(CoolingRequest? request = null)
    {
        Step(request);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        _fans.Forget();
    }

    private void Yield()
    {
        Control();
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Run(10);
        Assert.Equal(CoolingState.Yielded, _cooling.State);
        _fans.Forget();
    }

    private void AssertReleased(CoolingState state, string? warning)
    {
        Assert.Equal(state, _cooling.State);
        Assert.Equal(warning, _cooling.Warning);
        Assert.False(File.Exists(Backup));
    }

    private void AssertNoModeWrite() => Assert.DoesNotContain(_fans.Writes, write => write.StartsWith("mode"));

    [Fact]
    public void Curve_payload_selects_custom_tables_and_holds_ten_levels()
    {
        var expected = new byte[64];
        expected[0] = 0xFF;
        for (var level = 1; level <= 10; level++) expected[4 + level * 2] = (byte)level;
        Assert.Equal(expected, LenovoFirmware.BuildCurvePayload(FanCurve.Default));
        Assert.Throws<ArgumentOutOfRangeException>(() => LenovoFirmware.BuildCurvePayload([1, 2, 3, 4, 5, 6, 7, 8, 9, 11]));
    }

    public static TheoryData<string> BrokenGates =>
        ["manufacturer", "product", "bios", "smart fan", "no rows", "rpm", "boost", "tgp", "limit", "total", "dynamic", "full speed", "range"];

    [Theory]
    [MemberData(nameof(BrokenGates))]
    public void Any_failed_gate_condition_blocks_every_write(string condition)
    {
        var support = _fans.Support;
        FanSupport Alter(uint id, Func<FirmwareCapability, FirmwareCapability> change) =>
            support with { Capabilities = [.. support.Capabilities.Select(c => c.Id == id ? change(c) : c)] };
        FanSupport ReadOnly(uint id) => Alter(id, capability => capability with { Flags = 3 });
        _fans.Support = condition switch
        {
            "manufacturer" => support with { Manufacturer = "ASUS" },
            "product" => support with { Product = "82WQ" },
            "bios" => support with { BiosVersion = "LYCN51WW" },
            "smart fan" => support with { SmartFanVersion = 5 },
            "no rows" => support with { CustomRpmRows = [] },
            "rpm" => support with { CustomRpmRows = [[.. FanCurve.Rpm], [1400, 1700, 1900, 2500, 2700, 2900, 3100, 3500, 4500, 5300]] },
            "boost" => ReadOnly(0x0201FF00),
            "tgp" => ReadOnly(0x0202FF00),
            "limit" => ReadOnly(0x0203FF00),
            "total" => ReadOnly(0x0204FF00),
            "dynamic" => ReadOnly(0x020BFF00),
            "full speed" => ReadOnly(0x04020000),
            _ => Alter(0x02020300, capability => capability with { Default = 116 })
        };
        Step();
        Run(60);
        Step(_request with { Resume = 1 });
        Assert.Equal(Text(nameof(Strings.FanUnsupported)), _cooling.Warning);
        Assert.Empty(_fans.Writes);
        Assert.Equal(["support"], _fans.Reads);
        Assert.False(File.Exists(Backup));
        Step(_request with { Settings = Plain });
        Assert.Null(_cooling.Warning);
    }

    [Fact]
    public void Unsupported_bios_leaves_an_old_backup_for_manual_recovery()
    {
        Control();
        _fans.Support = _fans.Support with { BiosVersion = "LYCN51WW" };
        _cooling = Create();
        Step(_request with { Settings = Plain });
        Assert.Empty(_fans.Writes);
        Assert.Equal(Text(nameof(Strings.FanUnsupported)), _cooling.Warning);
        Assert.True(File.Exists(Backup));
    }

    [Fact]
    public void Defaults_never_touch_the_hardware()
    {
        foreach (var mode in Enum.GetValues<PowerMode>())
            Step(new(mode, ModeSettings.Defaults[mode], mode == Light, (int)mode));
        Run(30);
        Assert.Empty(_fans.Writes);
        Assert.Empty(_fans.Reads);
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void Entering_saves_the_previous_mode_then_writes_and_verifies_in_order()
    {
        Step();
        Assert.Equal(EnterWrites, _fans.Writes);
        Assert.Equal("""{"mode":3,"fullSpeed":false}""", File.ReadAllText(Backup));
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Null(_cooling.Warning);
        Assert.True(_cooling.ModeWritten);
        Assert.Equal(1, _fans.SavedReads);
        Assert.Equal("curve", _fans.Reads.Last());
        Run(1);
        Assert.False(_cooling.ModeWritten);
    }

    [Fact]
    public void Backup_is_on_disk_before_the_first_firmware_write()
    {
        string? content = null;
        _fans.Fails = call =>
        {
            if (!call.StartsWith("read ")) content ??= File.ReadAllText(Backup);
            return false;
        };
        Step();
        Assert.Equal("{\"mode\":3,\"fullSpeed\":false}", content);
        Assert.Equal([Backup], _folder.GetFiles().Select(file => file.FullName));
    }

    [Theory]
    [InlineData(FanMode.Auto, 75, "fullSpeed 0", DefaultCurve)]
    [InlineData(FanMode.Maximum, 0, "fullSpeed 1", DefaultCurve)]
    [InlineData(FanMode.Custom, 0, "fullSpeed 0", RaisedCurve)]
    public void Fan_setting_decides_full_speed_and_curve(FanMode fan, int limit, string fullSpeed, string curve)
    {
        Step(_request with { Settings = Curved with { Fan = fan, GpuTemperatureLimitC = limit } });
        Assert.Contains($"gpuLimit {(limit == 0 ? 87 : limit)}", _fans.Writes);
        Assert.Equal([fullSpeed, curve], _fans.Writes.TakeLast(2));
    }

    [Fact]
    public void Changes_update_values_without_leaving_custom()
    {
        Control();
        Step(_request with { Settings = FullSpeed });
        Assert.Contains("fullSpeed 1", _fans.Writes);
        Step(_request with { Settings = Curved });
        Assert.Equal(["fullSpeed 0", RaisedCurve], _fans.Writes.TakeLast(2));
        Step(_request with { Mode = Max });
        AssertNoModeWrite();
        Assert.Equal(0, _fans.SavedReads);
        Step(_request with { Settings = Plain });
        Assert.Equal(["gpuLimit 87", "mode 3"], _fans.Writes.TakeLast(2));
        Assert.True(_cooling.ModeWritten);
        AssertReleased(CoolingState.Idle, null);
    }

    [Fact]
    public void Periodic_check_reads_only_and_never_polls_the_saved_request()
    {
        Control();
        Run(9);
        Assert.Empty(_fans.Reads);
        Run(51);
        Assert.Empty(_fans.Writes);
        Assert.Equal(6, _fans.Reads.Count(read => read == "live"));
        Assert.Equal(0, _fans.SavedReads);
    }

    [Fact]
    public void Only_changed_values_are_corrected_and_only_three_times_a_minute()
    {
        Control();
        for (var i = 0; i < 3; i++)
        {
            _fans.Features[LenovoFirmware.GpuTemperatureLimit] = 87;
            Run(10);
        }
        Assert.Equal(["gpuLimit 75", "gpuLimit 75", "gpuLimit 75"], _fans.Writes);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        _fans.Curve = [.. FanCurve.Default];
        Run(10);
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        Assert.Equal(3u, _fans.Saved);
        _fans.Forget();
        Run(120);
        Assert.Empty(_fans.Writes);
        Step(_request with { Resume = 1 });
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Null(_cooling.Warning);
    }

    [Fact]
    public void Corrections_spread_over_time_do_not_stop_control()
    {
        Control();
        for (var i = 0; i < 5; i++)
        {
            _fans.Curve = [.. FanCurve.Default];
            Run(30);
        }
        Assert.Equal(5, _fans.Writes.Count);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
    }

    public static TheoryData<string> WriteSteps => [.. EnterWrites];

    [Theory]
    [MemberData(nameof(WriteSteps))]
    public void Failure_at_any_step_returns_the_previous_mode_and_stops_after_three_attempts(string step)
    {
        var attempts = 0;
        _fans.Fails = call => call == step && ++attempts > 0;
        Step();
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        Assert.Equal(3u, _fans.Live);
        Run(29);
        Assert.Equal(1, attempts);
        Run(1);
        Assert.Equal(2, attempts);
        Run(300);
        Assert.Equal(3, attempts);
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        _fans.Fails = _ => false;
        Step(_request with { Settings = Curved with { GpuTemperatureLimitC = 80 } });
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Null(_cooling.Warning);
    }

    [Fact]
    public void Failure_under_control_retries_after_thirty_seconds()
    {
        Control();
        _fans.Fails = call => call == "read live";
        Run(10);
        _fans.Fails = _ => false;
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        Run(29);
        Assert.Equal(CoolingState.Failed, _cooling.State);
        Run(1);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Null(_cooling.Warning);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(11)]
    public void Curve_readback_of_the_wrong_length_is_a_failure(int length)
    {
        _fans.ReadbackLength = length;
        Step();
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        Assert.Equal(3u, _fans.Saved);
    }

    [Fact]
    public void Wmi_failure_in_the_gate_is_retried()
    {
        _fans.Fails = call => call == "read support";
        Step();
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        _fans.Fails = _ => false;
        Run(30);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
    }

    [Fact]
    public void Unknown_saved_mode_is_not_overwritten()
    {
        _fans.Saved = 7;
        Step();
        Assert.Empty(_fans.Writes);
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
    }

    [Fact]
    public void Refused_custom_waits_one_second_then_warns_without_a_timed_retry()
    {
        var waited = 0;
        _fans.IsCustomRefused = true;
        _cooling = new(_fans, Backup, milliseconds => waited += milliseconds);
        Step();
        Assert.Equal(1000, waited);
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanAdapter)));
        Assert.Equal(["mode 255", "mode 3"], _fans.Writes);
        Run(300);
        Assert.Equal(2, _fans.Writes.Count);
        _fans.IsCustomRefused = false;
        Step(_request with { OnBattery = true });
        Assert.Null(_cooling.Warning);
        Step(_request with { OnBattery = false });
        Assert.Equal(CoolingState.Controlled, _cooling.State);
    }

    [Fact]
    public void Lost_custom_with_the_request_still_stored_is_an_adapter_problem()
    {
        Control();
        _fans.Live = LenovoFirmware.Balanced;
        Run(10);
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanAdapter)));
        Assert.Equal(["gpuLimit 87", "mode 3"], _fans.Writes);
        Assert.Null(_cooling.Notice);
        Run(300);
        Assert.Equal(2, _fans.Writes.Count);
    }

    [Fact]
    public void Battery_releases_and_mains_takes_control_again()
    {
        Control(_request with { Settings = FullSpeed });
        Step(_request with { OnBattery = true });
        Assert.Equal(["gpuLimit 87", "fullSpeed 0", "mode 3"], _fans.Writes);
        AssertReleased(CoolingState.Idle, null);
        Run(60);
        Assert.Equal(3, _fans.Writes.Count);
        Step(_request with { OnBattery = false });
        Assert.Equal(CoolingState.Controlled, _cooling.State);
    }

    [Fact]
    public void Resume_rewrites_every_value()
    {
        Control();
        Step(_request with { Resume = 1 });
        Assert.Equal(EnterWrites.Skip(1), _fans.Writes);
        Assert.Equal(0, _fans.SavedReads);
    }

    [Theory]
    [InlineData(Idle)]
    [InlineData(Light)]
    [InlineData(Medium)]
    public void Integrated_modes_write_no_gpu_feature(PowerMode mode)
    {
        Step(new(mode, ModeSettings.Defaults[mode] with { Fan = FanMode.Custom, FanCurve = Raised }, false, 0));
        Run(30);
        Step(_request with { OnBattery = true });
        Assert.Empty(_fans.GpuWrites);
        Assert.Equal("mode 3", _fans.Writes.Last());
    }

    [Fact]
    public void Gpu_values_follow_the_rtx()
    {
        _fans.IsRtx = false;
        Step();
        Assert.Equal(["mode 255", "fullSpeed 0", RaisedCurve], _fans.Writes);
        _fans.Forget();
        _fans.IsRtx = true;
        Run(2);
        Assert.Equal(EnterWrites.Skip(1), _fans.Writes);
        _fans.Forget();
        _fans.IsRtx = false;
        _fans.Features[LenovoFirmware.GpuTemperatureLimit] = 87;
        Run(20);
        Assert.Empty(_fans.Writes);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        _fans.IsRtx = true;
        Run(2);
        Assert.Equal(5, _fans.GpuWrites.Count());
    }

    [Fact]
    public void Extreme_mode_is_restored_as_performance()
    {
        _fans.PressFnQ(LenovoFirmware.Extreme);
        Step();
        Step(_request with { Settings = Plain });
        Assert.Equal(3u, _fans.Saved);
        Assert.DoesNotContain("mode 224", _fans.Writes);
    }

    [Fact]
    public void Existing_custom_mode_is_kept_and_gets_firmware_defaults_back()
    {
        _fans.PressFnQ(LenovoFirmware.Custom);
        Step();
        AssertNoModeWrite();
        Assert.False(_cooling.ModeWritten);
        Assert.Contains("\"mode\":255", File.ReadAllText(Backup));
        _fans.Forget();
        Step(_request with { Settings = Plain });
        Assert.Equal(255u, _fans.Live);
        Assert.Contains("gpuLimit 87", _fans.Writes);
        Assert.Contains(DefaultCurve, _fans.Writes);
        AssertNoModeWrite();
        AssertReleased(CoolingState.Idle, null);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"mode":224,"fullSpeed":true}""")]
    [InlineData("""{"mode":3}""")]
    public void Unreadable_backup_means_balanced_without_full_speed(string content)
    {
        _fans.PressFnQ(LenovoFirmware.Custom);
        _fans.Features[LenovoFirmware.FullSpeed] = 1;
        File.WriteAllText(Backup, content);
        Step(_request with { Settings = Plain });
        Assert.Equal(["fullSpeed 0", "mode 2"], _fans.Writes);
        AssertReleased(CoolingState.Idle, null);
    }

    [Fact]
    public void Restart_after_a_crash_keeps_the_original_backup()
    {
        Control(_request with { Settings = FullSpeed });
        _cooling = Create();
        Step();
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        AssertNoModeWrite();
        Assert.Equal("""{"mode":3,"fullSpeed":false}""", File.ReadAllText(Backup));
    }

    [Fact]
    public void Leftover_control_is_released_even_when_the_service_is_not_enabled()
    {
        Control();
        _cooling = Create();
        Step(_request with { Enabled = false });
        Assert.Equal(["gpuLimit 87", "mode 3"], _fans.Writes);
        AssertReleased(CoolingState.Idle, null);
    }

    [Fact]
    public void Stop_releases_control_and_respects_a_fresh_lenovo_choice()
    {
        Control();
        _cooling.ReleaseOnStop();
        Assert.Equal(["gpuLimit 87", "mode 3"], _fans.Writes);
        Assert.False(File.Exists(Backup));

        _cooling = Create();
        Control();
        _fans.PressFnQ(LenovoFirmware.Balanced);
        _cooling.ReleaseOnStop();
        Assert.Equal(["gpuLimit 87"], _fans.Writes);
        Assert.False(File.Exists(Backup));
    }

    [Fact]
    public void Failed_restore_keeps_the_backup_and_retries_three_times()
    {
        Control();
        var attempts = 0;
        _fans.Fails = call => call == "mode 3" && ++attempts > 0;
        Step(_request with { Settings = Plain });
        Assert.Equal(CoolingState.RestorePending, _cooling.State);
        Assert.Equal(Text(nameof(Strings.FanRestoreFailed)), _cooling.Warning);
        Run(9);
        Assert.Equal(1, attempts);
        Run(120);
        Assert.Equal(4, attempts);
        Assert.True(File.Exists(Backup));
        Assert.Equal(Text(nameof(Strings.FanRestoreFailed)), _cooling.Warning);
        _fans.Fails = _ => false;
        Step(_request with { Resume = 1 });
        Assert.Equal(3u, _fans.Saved);
        AssertReleased(CoolingState.Idle, null);
    }

    [Theory]
    [InlineData("mode")]
    [InlineData("selection")]
    public void Accepted_selection_restarts_an_exhausted_restore(string choice)
    {
        Control();
        var attempts = 0;
        _fans.Fails = call => call == "mode 3" && ++attempts > 0;
        Step(_request with { Settings = Plain });
        Run(60);
        Assert.Equal(4, attempts);
        Step(Choose(choice));
        Assert.Equal(5, attempts);
        Run(60);
        Assert.Equal(8, attempts);
        Assert.Equal(CoolingState.RestorePending, _cooling.State);
        _fans.Fails = _ => false;
        Step(_request with { Selected = true });
        Assert.Equal(3u, _fans.Saved);
        AssertReleased(CoolingState.Idle, null);
    }

    [Fact]
    public void Unconfirmed_restore_is_not_mistaken_for_fn_q()
    {
        Control();
        var failures = 0;
        _fans.Fails = call => call == "read saved" && _fans.Saved == 3 && failures++ == 0;
        Step(_request with { OnBattery = true });
        Assert.Equal(CoolingState.RestorePending, _cooling.State);
        Run(10);
        AssertReleased(CoolingState.Idle, null);
    }

    [Fact]
    public void Restore_failure_after_a_write_failure_ends_in_failed_and_retries()
    {
        _fans.Fails = call => call is "fullSpeed 0" or "mode 3";
        Step();
        Assert.Equal(CoolingState.RestorePending, _cooling.State);
        _fans.Fails = _ => false;
        Run(10);
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        Run(20);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
    }

    [Fact]
    public void Fn_q_yields_with_one_saved_read_and_no_mode_write()
    {
        Control(_request with { Settings = FullSpeed });
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Run(10);
        Assert.Equal(1, _fans.SavedReads);
        Assert.Equal(["gpuLimit 87", "fullSpeed 0"], _fans.Writes);
        Assert.False(_cooling.ModeWritten);
        AssertReleased(CoolingState.Yielded, null);
        Assert.Equal(Text(nameof(Strings.FanYielded)), _cooling.Notice);
        Assert.Equal(1u, _fans.Live);
    }

    [Fact]
    public void Yielded_survives_everything_the_user_did_not_choose()
    {
        Yield();
        void AssertStillYielded()
        {
            Assert.Empty(_fans.Writes);
            Assert.Equal(CoolingState.Yielded, _cooling.State);
        }
        Run(60);
        AssertStillYielded();
        Step(_request with { OnBattery = true });
        Assert.Null(_cooling.Notice);
        Step(_request with { OnBattery = false });
        Assert.NotNull(_cooling.Notice);
        Step(_request with { Resume = 1 });
        AssertStillYielded();
        _fans.IsRtx = false;
        Run(15);
        _fans.IsRtx = true;
        Run(15);
        AssertStillYielded();
        Step(_request with { Settings = Curved with { SustainedWatts = 40 } });
        Step(_request with { Settings = Curved with { FanCurve = [.. Raised] } });
        AssertStillYielded();
        Assert.NotNull(_cooling.Notice);
    }

    [Fact]
    public void Yielded_survives_a_mode_change_caused_by_the_power_source()
    {
        Step(_request with { Mode = Max });
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Run(10);
        _fans.Forget();
        Step(_request with { Mode = Game, Settings = Curved with { GpuTemperatureLimitC = 80 }, OnBattery = true });
        Run(5);
        Step(_request with { OnBattery = false });
        Run(5);
        Assert.Empty(_fans.Writes);
        Assert.Equal(CoolingState.Yielded, _cooling.State);
    }

    public static TheoryData<string> UserChoices => ["mode", "selection", "fan", "curve", "limit", "boot"];

    private CoolingRequest Choose(string choice) => choice switch
    {
        "mode" => _request with { Mode = Max },
        "selection" => _request with { Selected = true },
        "fan" => _request with { Settings = FullSpeed },
        "curve" => _request with { Settings = Curved with { FanCurve = [.. FanCurve.Default] } },
        "limit" => _request with { Settings = Curved with { GpuTemperatureLimitC = 80 } },
        _ => _request with { NewBoot = true }
    };

    [Theory]
    [MemberData(nameof(UserChoices))]
    public void User_choice_ends_yielded_in_the_same_tick(string choice)
    {
        Yield();
        Step(Choose(choice));
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Equal("mode 255", _fans.Writes[0]);
        Assert.Null(_cooling.Notice);
        Assert.Contains("\"mode\":1", File.ReadAllText(Backup));
    }

    [Theory]
    [MemberData(nameof(UserChoices))]
    public void User_choice_right_after_fn_q_wins_over_it(string choice)
    {
        Control();
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Step(Choose(choice));
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Equal("mode 255", _fans.Writes[0]);
        Assert.Contains("\"mode\":1", File.ReadAllText(Backup));
    }

    // Unreadable modes hide the Fn+Q press until after the PowerModes choice.
    [Theory]
    [InlineData("mode", 0)]
    [InlineData("selection", 30)]
    public void User_choice_wins_over_fn_q_hidden_by_failed_reads(string choice, int seconds)
    {
        Control();
        _fans.Fails = call => call is "read live" or "read saved";
        Run(10);
        Assert.Equal(CoolingState.RestorePending, _cooling.State);
        _fans.PressFnQ(LenovoFirmware.Quiet);
        _fans.Fails = _ => false;
        Step(Choose(choice));
        Assert.NotEqual(CoolingState.Yielded, _cooling.State);
        Run(seconds);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Null(_cooling.Notice);
        Assert.Contains("\"mode\":1", File.ReadAllText(Backup));
    }

    [Theory]
    [MemberData(nameof(UserChoices))]
    public void User_choice_wins_over_fn_q_when_the_live_mode_fails_on_that_tick(string choice)
    {
        Control();
        _fans.PressFnQ(LenovoFirmware.Quiet);
        _fans.Fails = call => call == "read live";
        Step(Choose(choice));
        _fans.Fails = _ => false;
        AssertNoModeWrite();
        AssertReleased(CoolingState.Failed, Text(nameof(Strings.FanFailed)));
        Run(30);
        Assert.Equal(CoolingState.Controlled, _cooling.State);
    }

    [Fact]
    public void Fn_q_after_a_choice_that_saw_custom_still_yields()
    {
        Control();
        Step(_request with { Selected = true });
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Run(10);
        AssertReleased(CoolingState.Yielded, null);
    }

    [Fact]
    public void Yielded_ends_without_control_when_defaults_are_saved()
    {
        Yield();
        Step(_request with { Settings = Plain });
        Assert.Equal(CoolingState.Idle, _cooling.State);
        Assert.Null(_cooling.Notice);
        Assert.Empty(_fans.Writes);
    }

    [Fact]
    public void A_new_process_starts_without_yielded()
    {
        Yield();
        _cooling = Create();
        Step();
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Contains("\"mode\":1", File.ReadAllText(Backup));
    }

    [Fact]
    public void Fn_q_just_before_unplugging_yields()
    {
        Control();
        _fans.PressFnQ(LenovoFirmware.Quiet);
        Step(_request with { OnBattery = true });
        AssertNoModeWrite();
        Assert.Null(_cooling.Notice);
        _fans.Forget();
        Step(_request with { OnBattery = false });
        Assert.Empty(_fans.Writes);
        Assert.NotNull(_cooling.Notice);
        AssertReleased(CoolingState.Yielded, null);
    }

    [Fact]
    public void Write_failure_after_fn_q_yields()
    {
        Control();
        _fans.Curve = [.. FanCurve.Default];
        _fans.Fails = call =>
        {
            if (!call.StartsWith("curve")) return false;
            _fans.PressFnQ(LenovoFirmware.Quiet);
            return true;
        };
        Run(10);
        AssertNoModeWrite();
        AssertReleased(CoolingState.Yielded, null);
    }

    [Fact]
    public void Yield_retries_only_missing_steps_and_never_sets_a_mode()
    {
        Control(_request with { Settings = FullSpeed });
        _fans.PressFnQ(LenovoFirmware.Quiet);
        _fans.Fails = call => call == "fullSpeed 0";
        Run(10);
        Assert.Equal(CoolingState.RestorePending, _cooling.State);
        Assert.Equal(Text(nameof(Strings.FanRestoreFailed)), _cooling.Warning);
        _fans.Forget();
        _fans.Fails = _ => false;
        Run(10);
        Assert.Equal(["fullSpeed 0"], _fans.Writes);
        Assert.Equal(0, _fans.SavedReads);
        AssertReleased(CoolingState.Yielded, null);
    }

    [Fact]
    public void User_choice_during_an_unfinished_yield_completes_it_and_enters()
    {
        Control(_request with { Settings = FullSpeed });
        _fans.PressFnQ(LenovoFirmware.Quiet);
        _fans.Fails = call => call == "fullSpeed 0";
        Run(10);
        _fans.Fails = _ => false;
        Step(_request with { Selected = true });
        Assert.Equal(CoolingState.Controlled, _cooling.State);
        Assert.Contains("\"mode\":1", File.ReadAllText(Backup));
    }

    [Theory]
    [InlineData(Idle, true, null)]
    [InlineData(Medium, true, null)]
    [InlineData(Game, false, null)]
    [InlineData(Game, true, 61)]
    [InlineData(Max, true, 61)]
    public void Rtx_temperature_is_read_only_in_rtx_modes_while_awake(PowerMode mode, bool isAwake, int? expected)
    {
        _fans.IsAwake = isAwake;
        var sensors = _cooling.AddReadings(new(48, 10, 2400), mode);
        Assert.Equal(expected, sensors.GpuTemperatureC);
        Assert.Equal(4400, sensors.Fan1Rpm);
        Assert.Equal(4300, sensors.Fan2Rpm);
        Assert.Equal(expected.HasValue, _fans.Reads.Contains("feature 05050000"));
        Assert.Equal(expected, sensors.WithGpu(true, () => (null, null, 90, 2100)).GpuTemperatureC);
        Assert.Equal(70, sensors.WithGpu(true, () => (70, null, 90, 2100)).GpuTemperatureC);
    }

    [Theory]
    [InlineData(0, 10_001, null, null)]
    [InlineData(121, 0, null, 0)]
    [InlineData(120, 10_000, 120, 10_000)]
    [InlineData(1, uint.MaxValue, 1, null)]
    public void Implausible_readings_become_unknown(uint temperature, uint rpm, int? expectedTemperature, int? expectedRpm)
    {
        _fans.Features[LenovoFirmware.GpuTemperature] = temperature;
        _fans.Features[LenovoFirmware.Fan1Rpm] = rpm;
        _fans.Fails = call => call == "read feature 04030002";
        var sensors = _cooling.AddReadings(new(), Game);
        Assert.Equal(expectedTemperature, sensors.GpuTemperatureC);
        Assert.Equal(expectedRpm, sensors.Fan1Rpm);
        Assert.Null(sensors.Fan2Rpm);
    }
}
