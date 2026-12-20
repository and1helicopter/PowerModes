using System.Text.Json;
using PowerModes.Core;

namespace PowerModes.Tests;

public class ModeTests
{
    [Theory]
    [InlineData(PowerMode.Idle, 10, 10, 0, 90, 2400)]
    [InlineData(PowerMode.Light, 15, 15, 0, 80, 0)]
    [InlineData(PowerMode.Medium, 25, 30, 0, 60, 0)]
    [InlineData(PowerMode.Game, 45, 55, 0, 50, 0)]
    [InlineData(PowerMode.Max, 45, 55, 4, 33, 0)]
    public void Plan_maps_defaults(PowerMode mode, int sustained, int peak, int boost, int epp, int frequency)
    {
        var plan = ModeEngine.BuildPlan(mode, ModeSettings.Defaults[mode]);
        Assert.Contains($"--stapm-limit={sustained * 1000}", plan.UxtuArguments);
        Assert.Contains($"--slow-limit={sustained * 1000}", plan.UxtuArguments);
        Assert.Contains($"--fast-limit={peak * 1000}", plan.UxtuArguments);
        Assert.Equal(boost, plan.BoostMode);
        Assert.Equal(epp, plan.Epp);
        Assert.Equal(frequency, plan.MaximumFrequencyMhz);
        Assert.Equal(mode is PowerMode.Game or PowerMode.Max, plan.UxtuArguments.Any(arg => arg.StartsWith("--vrm-current")));
        Assert.DoesNotContain(plan.UxtuArguments, arg => arg.StartsWith("--vrmgfx-current=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Battery_skips_max()
    {
        Assert.Equal(PowerMode.Idle, ModeEngine.Next(PowerMode.Game, true, ModeSettings.Defaults));
        Assert.False(ModeEngine.CanSelect(PowerMode.Max, true, ModeSettings.Defaults));
    }

    [Fact]
    public void Invalid_temperature_fails_validation()
    {
        var settings = ModeSettings.Defaults[PowerMode.Game] with { TemperatureLimitC = 85 };
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.Validate(PowerMode.Game));
    }

    [Fact]
    public void Battery_fallback_changes_manual_max_to_game_and_keeps_it_after_ac_return()
    {
        var session = new ModeSession();
        session.SetManual(PowerMode.Max);
        var onBattery = session.SetBattery(true, ModeSettings.Defaults);
        var onAc = session.SetBattery(false, ModeSettings.Defaults);
        Assert.Equal(PowerMode.Game, onBattery.EffectiveMode);
        Assert.Equal(PowerMode.Game, onAc.EffectiveMode);
        Assert.Equal(PowerMode.Game, session.ManualMode);
    }

    [Fact]
    public void Idle_cannot_be_disallowed_on_battery()
    {
        var settings = ModeSettings.Defaults[PowerMode.Idle] with { AllowedOnBattery = false };
        Assert.Throws<ArgumentException>(() => settings.Validate(PowerMode.Idle));
    }
}

public class CoolingSettingsTests
{
    private static ModeSettings With(PowerMode mode, FanMode fan = FanMode.Auto, int[]? curve = null, int limit = 0) =>
        ModeSettings.Defaults[mode] with { Fan = fan, FanCurve = curve, GpuTemperatureLimitC = limit };

    [Fact]
    public void Defaults_leave_the_fans_and_the_rtx_limit_alone()
    {
        Assert.Equal(5, ModeSettings.Defaults.Count);
        foreach (var (mode, settings) in ModeSettings.Defaults)
        {
            Assert.Equal(FanMode.Auto, settings.Fan);
            Assert.Null(settings.FanCurve);
            Assert.Equal(0, settings.GpuTemperatureLimitC);
            settings.Validate(mode);
        }
    }

    public static TheoryData<int[]> BadCurves =>
    [
        [1, 2, 3, 4, 5, 6, 7, 8, 9],
        [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 10],
        [0, 2, 3, 4, 5, 6, 7, 8, 9, 10],
        [1, 2, 3, 4, 5, 6, 7, 8, 9, 11],
        [1, 2, 5, 4, 5, 6, 7, 8, 9, 10],
        [1, 1, 1, 1, 1, 3, 4, 6, 8, 10],
        [1, 1, 1, 1, 2, 3, 4, 6, 8, 9]
    ];

    [Theory]
    [MemberData(nameof(BadCurves))]
    public void Bad_curves_are_rejected_even_when_not_in_use(int[] curve)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => With(PowerMode.Idle, FanMode.Custom, curve).Validate(PowerMode.Idle));
        Assert.Throws<ArgumentOutOfRangeException>(() => With(PowerMode.Idle, FanMode.Auto, curve).Validate(PowerMode.Idle));
    }

    [Fact]
    public void Custom_needs_a_curve_and_the_fan_setting_must_exist()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => With(PowerMode.Game, FanMode.Custom).Validate(PowerMode.Game));
        Assert.Throws<ArgumentOutOfRangeException>(() => With(PowerMode.Game, (FanMode)3).Validate(PowerMode.Game));
    }

    [Theory]
    [InlineData(PowerMode.Game, 74)]
    [InlineData(PowerMode.Game, 88)]
    [InlineData(PowerMode.Max, -1)]
    [InlineData(PowerMode.Idle, 75)]
    [InlineData(PowerMode.Light, 75)]
    [InlineData(PowerMode.Medium, 75)]
    public void Rtx_limit_outside_its_range_or_mode_is_rejected(PowerMode mode, int limit) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => With(mode, limit: limit).Validate(mode));

    [Theory]
    [InlineData(PowerMode.Game, 0)]
    [InlineData(PowerMode.Game, 75)]
    [InlineData(PowerMode.Max, 87)]
    public void Boundary_limits_and_the_minimum_curve_are_accepted(PowerMode mode, int limit) =>
        With(mode, FanMode.Custom, [.. FanCurve.Minimum], limit).Validate(mode);

    [Fact]
    public void Json_without_the_new_fields_keeps_the_other_values()
    {
        const string old = """
            {"temperatureLimitC":70,"sustainedWatts":40,"peakWatts":50,"boostEnabled":true,"maximumFrequencyMhz":4000,"allowedOnBattery":false}
            """;
        Assert.Equal(new(70, 40, 50, true, 4000, false), JsonSerializer.Deserialize<ModeSettings>(old, Protocol.Json));
        var settings = With(PowerMode.Game, FanMode.Custom, [1, 2, 3, 4, 5, 6, 8, 9, 10, 10], 75);
        var json = JsonSerializer.Serialize(settings, Protocol.Json);
        Assert.EndsWith("\"fan\":\"Custom\",\"fanCurve\":[1,2,3,4,5,6,8,9,10,10],\"gpuTemperatureLimitC\":75}", json);
        Assert.True(settings.HasSameCooling(JsonSerializer.Deserialize<ModeSettings>(json, Protocol.Json)!));
    }

    [Fact]
    public void Cooling_compares_curves_by_value()
    {
        var settings = With(PowerMode.Game, FanMode.Custom, [.. FanCurve.Default], 75);
        Assert.True(settings.HasSameCooling(settings with { FanCurve = [.. FanCurve.Default], SustainedWatts = 30 }));
        Assert.False(settings.HasSameCooling(settings with { FanCurve = [.. FanCurve.Minimum] }));
        Assert.False(settings.HasSameCooling(settings with { FanCurve = null }));
        Assert.False(settings.HasSameCooling(settings with { Fan = FanMode.Maximum }));
        Assert.False(settings.HasSameCooling(settings with { GpuTemperatureLimitC = 80 }));
    }

    [Fact]
    public void Moving_a_point_keeps_the_curve_rising_and_above_the_minimum()
    {
        Assert.Equal([1, 2, 9, 9, 9, 9, 9, 9, 9, 10], FanCurve.Move(FanCurve.Default, 2, 9));
        Assert.Equal([1, 2, 3, 4, 4, 4, 4, 8, 9, 10], FanCurve.Move(FanCurve.Default, 6, 1));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], FanCurve.Move(FanCurve.Default, 9, 4));
        for (var point = 0; point < FanCurve.Points; point++)
        {
            for (var level = 0; level <= 11; level++)
                FanCurve.Validate(FanMode.Custom, FanCurve.Move(FanCurve.Default, point, level));
        }
    }
}

public class ModeSessionTests
{
    [Fact]
    public void Override_survives_new_rule_apps_until_every_rule_exits()
    {
        var session = new ModeSession();
        session.SetManual(PowerMode.Light);
        session.UpdateRuleProcesses([new KeyValuePair<string, PowerMode>("game-a", PowerMode.Game)], false, ModeSettings.Defaults);
        session.SetManual(PowerMode.Medium);
        session.UpdateRuleProcesses([new KeyValuePair<string, PowerMode>("game-a", PowerMode.Game), new("game-b", PowerMode.Max)], false, ModeSettings.Defaults);
        Assert.Equal(PowerMode.Medium, session.TemporaryOverride);
        session.UpdateRuleProcesses([new KeyValuePair<string, PowerMode>("game-b", PowerMode.Max)], false, ModeSettings.Defaults);
        Assert.Equal(PowerMode.Medium, session.TemporaryOverride);
        session.UpdateRuleProcesses([], false, ModeSettings.Defaults);
        Assert.Null(session.TemporaryOverride);
        Assert.Equal(PowerMode.Light, session.ManualMode);
    }
}
