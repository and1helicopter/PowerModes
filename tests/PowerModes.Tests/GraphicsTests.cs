using PowerModes.Core;
using PowerModes.Service;
using PowerModes.Tray;

namespace PowerModes.Tests;

public class GraphicsTests
{
    private sealed class Hardware : IGraphicsHardware
    {
        public bool Ready;
        public int Requests;
        public List<bool> Notifications { get; } = [];
        public bool IsReady() => Ready;
        public bool RequestHybrid() { Requests++; return true; }
        public void NotifyPresence(bool present) => Notifications.Add(present);
    }

    [Theory]
    [InlineData(PowerMode.Game)]
    [InlineData(PowerMode.Max)]
    public void Gaming_connects_once_waits_for_enumeration_and_rechecks_after_resume(PowerMode mode)
    {
        var hw = new Hardware();
        var gpu = new GamingGraphics(hw);
        foreach (var other in new[] { PowerMode.Idle, PowerMode.Light, PowerMode.Medium })
            gpu.Update(other, 0, false, 0);
        Assert.Equal(0, hw.Requests);
        Assert.Null(gpu.Update(mode, 0, false, 0));
        Assert.Null(gpu.Update(mode, 0, false, 1000));
        Assert.Empty(hw.Notifications);
        hw.Ready = true;
        Assert.Null(gpu.Update(mode, 0, false, 2000));
        Assert.Equal([true], hw.Notifications);
        gpu.Update(mode, 0, false, 20000);
        gpu.Update(PowerMode.Medium, 0, false, 21000);
        gpu.Update(mode, 0, false, 22000);
        Assert.Equal(1, hw.Requests);
        hw.Ready = false;
        gpu.Update(mode, 1, false, 23000);
        Assert.Equal(2, hw.Requests);
    }

    [Fact]
    public void Missing_card_warns_without_repeated_writes_and_recovers_when_detected()
    {
        var hw = new Hardware();
        var gpu = new GamingGraphics(hw);
        string? warning = null;
        for (var time = 0; time <= 30000; time += 1000)
            warning = gpu.Update(PowerMode.Game, 0, false, time);
        Assert.Contains("RTX", warning);
        Assert.Equal(1, hw.Requests);
        Assert.Equal([false], hw.Notifications);
        hw.Ready = true;
        Assert.Null(gpu.Update(PowerMode.Game, 0, false, 41000));
    }

    [Fact]
    public void Load_combines_processes_on_the_busiest_engine_and_separates_adapters()
    {
        var samples = new GpuSensors();
        static Dictionary<string, long> Snapshot(long factor) => new()
        {
            ["pid_1_amd_eng_0"] = 1500000 * factor,
            ["pid_2_amd_eng_0"] = 2500000 * factor,
            ["pid_1_amd_eng_1"] = 3000000 * factor,
            ["pid_2_nv_eng_0"] = 9000000 * factor
        };
        Assert.Null(samples.Measure(Snapshot(1), "amd", "nv", 5000).Load);
        var result = samples.Measure(Snapshot(2), "amd", "nv", 6000);
        Assert.Equal(40, result.Load);
        Assert.Equal(9000000L, result.NvidiaWork);
        Assert.Null(samples.Measure(Snapshot(3), "amd", null, 7000).NvidiaWork);
        Assert.Null(samples.Measure(Snapshot(4), "amd", "nv", 8000).NvidiaWork);
        Assert.Null(samples.Measure(Snapshot(5), "amd", "nv", 20000).Load);
    }
}
