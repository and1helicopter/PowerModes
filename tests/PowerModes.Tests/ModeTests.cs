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
