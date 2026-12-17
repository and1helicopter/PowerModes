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
        public EjectResult Result = EjectResult.WaitingForSleep;
        public int Ejections;
        public EjectResult TryEjectSleepingRtx() { Ejections++; return Result; }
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
    [InlineData(PowerMode.Idle)]
    [InlineData(PowerMode.Light)]
    [InlineData(PowerMode.Medium)]
    public void Sleeping_card_is_ejected_only_after_firmware_confirmation(PowerMode mode)
    {
        var hw = new Hardware { Mode = GraphicsMode.Hybrid, Ready = true, Result = EjectResult.Requested };
        var gpu = new GamingGraphics(hw, _backup);
        gpu.Update(mode, 0, false, 0);
        gpu.Update(mode, 0, false, 4000);
        Assert.Equal(0, hw.Ejections);
        gpu.Update(mode, 0, false, 5000);
        Assert.Equal(1, hw.Ejections);
        Assert.Empty(hw.Notifications);
        hw.Ready = false;
        Assert.Null(gpu.Update(mode, 0, false, 6000));
        Assert.Equal([false], hw.Notifications);
        gpu.Update(PowerMode.Game, 0, false, 7000);
        Assert.Equal(GraphicsMode.Hybrid, hw.Mode);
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
    public void Game_exit_picks_up_sleep_without_waiting_for_eject_cooldown()
    {
        var hw = new Hardware { Mode = GraphicsMode.Hybrid, Ready = true };
        var gpu = new GamingGraphics(hw, _backup);
        gpu.Update(PowerMode.Game, 0, false, 0);
        gpu.Update(PowerMode.Idle, 0, false, 1000);
        gpu.Update(PowerMode.Idle, 0, false, 6000);
        Assert.Equal(1, hw.Ejections);
        Assert.Equal(Locale.Neutral(nameof(Strings.GpuWaiting)), gpu.Update(PowerMode.Idle, 0, false, 16000));
        hw.Result = EjectResult.Requested;
        gpu.Update(PowerMode.Idle, 0, false, 18000);
        Assert.Equal(3, hw.Ejections);
        hw.Ready = false;
        Assert.Null(gpu.Update(PowerMode.Idle, 0, false, 19000));
        Assert.False(hw.Notifications.Last());
    }

    [Fact]
    public void Windows_veto_keeps_the_long_cooldown_and_switching_to_game_cancels_retry()
    {
        var hw = new Hardware { Ready = true, Result = EjectResult.Rejected };
        var gpu = new GamingGraphics(hw, _backup);
        gpu.Update(PowerMode.Idle, 0, false, 0);
        gpu.Update(PowerMode.Idle, 0, false, 5000);
        Assert.Equal(Locale.Neutral(nameof(Strings.GpuEjectRejected)), gpu.Update(PowerMode.Idle, 0, false, 15000));
        gpu.Update(PowerMode.Idle, 0, false, 25000);
        gpu.Update(PowerMode.Game, 0, false, 27000);
        gpu.Update(PowerMode.Game, 0, false, 36000);
        Assert.Equal(1, hw.Ejections);
        Assert.Equal(GraphicsMode.Hybrid, hw.Mode);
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
    public void Vram_usage_does_not_require_an_NVIDIA_temperature_reading()
    {
        var graphics = new GpuReadings(Dedicated: 512L << 20, NvidiaPresent: true,
            NvidiaDedicated: 3L << 30, MemoryCapacity: 8L << 30);
        Assert.Equal(3L << 30, graphics.MemoryUsed);
        Assert.Equal(0.375, graphics.MemoryFraction);
        Assert.Contains("RTX", graphics.MemoryLabel(new()));
        Assert.Contains("72°", graphics.MemoryLabel(new(VramTemperatureC: 72)));
        Assert.Contains("RTX 4060", graphics.MemoryHint);
        Assert.Equal("—", (graphics with { NvidiaDedicated = null }).MemoryText);
        Assert.Equal(0, (graphics with { NvidiaDedicated = 0 }).MemoryFraction);
    }

    [Fact]
    public void Detached_RTX_shows_Radeon_dedicated_usage_without_shared_memory()
    {
        var graphics = new GpuReadings(Dedicated: 512L << 20, Shared: 2L << 30, NvidiaPresent: false,
            MemoryCapacity: 4L << 30);
        Assert.Equal(512L << 20, graphics.MemoryUsed);
        Assert.Equal(0.125, graphics.MemoryFraction);
        Assert.Contains("780M", graphics.MemoryLabel(new()));
        Assert.Contains("512", graphics.MemoryText);
        Assert.Null((graphics with { MemoryCapacity = 0 }).MemoryFraction);
        Assert.Null(new GpuReadings().MemoryHint);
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
        Assert.Equal(2, result.ActivePid);
        Assert.Null(samples.Measure(Snapshot(3), "amd", null, 7000).NvidiaWork);
        Assert.Null(samples.Measure(Snapshot(4), "amd", "nv", 8000).NvidiaWork);
        Assert.Null(samples.Measure(Snapshot(5), "amd", "nv", 20000).Load);
    }

    [Fact]
    public void Only_measured_RTX_work_counts_and_process_totals_span_engines()
    {
        var samples = new GpuSensors();
        static Dictionary<string, long> Snapshot(long n) => new()
        {
            ["pid_20_nv_eng_1"] = 10 * n,
            ["pid_20_nv_eng_2"] = 15 * n,
            ["pid_30_nv_eng_1"] = 22 * n,
            ["pid_40_nv_eng_1"] = 9000000,
            ["pid_50_amd_eng_1"] = 1000 * n
        };
        Assert.Null(samples.Measure(Snapshot(1), "amd", "nv", 5000).ActivePid);
        Assert.Equal(20, samples.Measure(Snapshot(2), "amd", "nv", 6000).ActivePid);
        Assert.Null(samples.Measure(Snapshot(2), "amd", "nv", 7000).ActivePid);
        Assert.Null(samples.Measure(Snapshot(3), "amd", "nv", 15000).ActivePid);
    }
}
