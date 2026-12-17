using PowerModes.Core;
using PowerModes.Service;
using PowerModes.Tray;

namespace PowerModes.Tests;

public class GraphicsTests : IDisposable
{
    private readonly string _backup = Path.Combine(Path.GetTempPath(), $"PowerModes-{Guid.NewGuid()}.json");
    public void Dispose() => File.Delete(_backup);

    private sealed class Hardware : IGraphicsHardware
    {
        public bool Ready;
        public int Requests;
        public List<bool> Notifications { get; } = [];
        public bool Radeon = true;
        public bool IgnoreWrites;
        public GraphicsMode? Mode = GraphicsMode.Integrated;
        public (bool Radeon, bool Rtx) Adapters() => (Radeon, Ready);
        public GraphicsMode? ReadMode() => Mode;
        public void SetMode(GraphicsMode mode)
        {
            Requests++;
            if (!IgnoreWrites) Mode = mode;
        }
        public void NotifyPresence(bool present) => Notifications.Add(present);
    }

    [Theory]
    [InlineData(PowerMode.Game)]
    [InlineData(PowerMode.Max)]
    public void Gaming_connects_once_waits_for_enumeration_and_rechecks_after_resume(PowerMode mode)
    {
        var hw = new Hardware();
        var gpu = new GamingGraphics(hw, _backup);
        foreach (var other in new[] { PowerMode.Light, PowerMode.Medium })
            gpu.Update(other, 0, false, 0);
        Assert.Equal(0, hw.Requests);
        Assert.Null(gpu.Update(mode, 0, false, 0));
        Assert.Null(gpu.Update(mode, 0, false, 1000));
        Assert.Empty(hw.Notifications);
        hw.Ready = true;
        Assert.Null(gpu.Update(mode, 0, false, 2000));
        Assert.Equal([true], hw.Notifications);
        gpu.Update(mode, 0, false, 20000);
        gpu.Update(mode, 0, false, 22000);
        Assert.Equal(1, hw.Requests);
        hw.Ready = false;
        hw.Mode = GraphicsMode.Auto;
        gpu.Update(mode, 1, false, 23000);
        Assert.Equal(2, hw.Requests);
    }

    [Fact]
    public void Missing_card_warns_without_repeated_writes_and_recovers_when_detected()
    {
        var hw = new Hardware();
        var gpu = new GamingGraphics(hw, _backup);
        string? warning = null;
        for (var time = 0; time <= 30000; time += 1000)
            warning = gpu.Update(PowerMode.Game, 0, false, time);
        Assert.Contains("RTX", warning);
        Assert.Equal(1, hw.Requests);
        Assert.Equal([false], hw.Notifications);
        hw.Ready = true;
        Assert.Null(gpu.Update(PowerMode.Game, 0, false, 41000));
    }

    [Theory]
    [InlineData(PowerMode.Light)]
    [InlineData(PowerMode.Medium)]
    public void Low_modes_keep_RTX_disconnected_across_restart_and_restore_on_stop(PowerMode next)
    {
        var hw = new Hardware { Mode = GraphicsMode.Auto, Ready = true };
        var gpu = new GamingGraphics(hw, _backup);
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 0));
        Assert.Equal(GraphicsMode.Integrated, hw.Mode);
        hw.Ready = false;
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 1000));
        Assert.Null(gpu.Update(PowerMode.Idle, 1, true, 2000));
        Assert.Equal(1, hw.Requests);
        gpu = new GamingGraphics(hw, _backup);
        Assert.Null(gpu.Update(next, 0, true, 3000));
        Assert.Equal(GraphicsMode.Integrated, hw.Mode);
        Assert.Equal(1, hw.Requests);
        gpu.ReleaseIdle();
        Assert.Equal(GraphicsMode.Auto, hw.Mode);
        Assert.False(File.Exists(_backup));
    }

    [Theory]
    [InlineData(PowerMode.Idle)]
    [InlineData(PowerMode.Light)]
    [InlineData(PowerMode.Medium)]
    public void Low_modes_warn_if_display_keeps_RTX_and_gaming_cancels_pending_detach(PowerMode mode)
    {
        var hw = new Hardware { Mode = GraphicsMode.Hybrid, Ready = true };
        var gpu = new GamingGraphics(hw, _backup);
        for (int time = 0; time < 15000; time += 1000)
            Assert.Null(gpu.Update(mode, 0, false, time));
        Assert.Contains("RTX", gpu.Update(mode, 0, false, 15000));
        Assert.Equal([true, true, true], hw.Notifications);
        Assert.Equal(1, hw.Requests);
        Assert.Null(gpu.Update(PowerMode.Game, 0, false, 16000));
        Assert.Equal(GraphicsMode.Hybrid, hw.Mode);
        Assert.Null(gpu.Update(PowerMode.Game, 0, false, 17000));
        Assert.False(File.Exists(_backup));
    }

    [Fact]
    public void Idle_verifies_firmware_and_retries_rejected_write()
    {
        var hw = new Hardware { Mode = GraphicsMode.Hybrid, IgnoreWrites = true };
        var gpu = new GamingGraphics(hw, _backup);
        gpu.Update(PowerMode.Idle, 0, false, 0);
        Assert.Contains("RTX", gpu.Update(PowerMode.Idle, 0, false, 15000));
        hw.IgnoreWrites = false;
        gpu.Update(PowerMode.Idle, 0, false, 30000);
        Assert.Equal(GraphicsMode.Integrated, hw.Mode);
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 31000));
        gpu.ReleaseIdle();
        Assert.Equal(GraphicsMode.Hybrid, hw.Mode);
        Assert.False(File.Exists(_backup));
    }

    [Fact]
    public void Idle_reapplies_if_firmware_reconnects_the_card_and_accepts_late_detachment()
    {
        var hw = new Hardware();
        var gpu = new GamingGraphics(hw, _backup);
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 0));
        hw.Mode = GraphicsMode.Hybrid;
        hw.Ready = true;
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 40000));
        Assert.Equal(GraphicsMode.Integrated, hw.Mode);
        Assert.NotNull(gpu.Update(PowerMode.Idle, 0, false, 55000));
        hw.Ready = false;
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 65000));
        Assert.Equal(1, hw.Requests);
    }

    [Fact]
    public void Idle_leaves_dedicated_only_and_unsupported_hardware_alone()
    {
        var hw = new Hardware { Mode = GraphicsMode.Hybrid, Radeon = false, Ready = true };
        var gpu = new GamingGraphics(hw, _backup);
        Assert.NotNull(gpu.Update(PowerMode.Idle, 0, false, 0));
        hw.Radeon = true;
        hw.Mode = null;
        Assert.NotNull(gpu.Update(PowerMode.Idle, 1, false, 1000));
        Assert.Equal(0, hw.Requests);
        Assert.False(File.Exists(_backup));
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
