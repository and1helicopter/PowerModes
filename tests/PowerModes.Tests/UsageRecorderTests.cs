using System.Diagnostics;
using PowerModes.Core;
using PowerModes.Tray;

namespace PowerModes.Tests;

public sealed class UsageRecorderTests : IDisposable
{
    private const int Day = UsageFiles.DaySeconds;
    private const long Today = 20_806; // days since 1970
    private const long Noon = Today * Day + Day / 2;
    private static readonly UsageSample Both = new(45, 4000, 90, 2200);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("PowerModes-usage-");
    private readonly UsageRecorder _recorder;

    public UsageRecorderTests() => _recorder = new(Folder);

    private string Folder => Path.Combine(_root.FullName, "usage");
    public void Dispose() => _root.Delete(true);

    private static KeyValuePair<long, UsageSample> At(long second, int watts = 45) =>
        new(second, Both with { CpuWatts = (ushort)watts });

    private string FileOf(long day) => UsageFiles.PathOf(Folder, day);

    private UsageSample Slot(long second) =>
        UsageSample.Read(File.ReadAllBytes(FileOf(second / Day)).AsSpan((int)(second % Day) * UsageSample.Size, UsageSample.Size));

    // Polls once a second, as the tray does, and waits for background work.
    private async Task Poll(long first, int seconds, UsageSample? sample)
    {
        for (var offset = 0; offset < seconds; offset++)
        {
            _recorder.Record(first + offset, sample);
            await _recorder.Work;
        }
    }

    private static int Count(UsageReading reading) => reading.Summary[UsageMetric.CpuWatts].Buckets.Sum(bucket => bucket.Count);

    [Fact]
    public void Slot_position_is_the_second_of_the_utc_day()
    {
        var second = new DateTimeOffset(2026, 12, 19, 1, 2, 3, TimeSpan.Zero).ToUnixTimeSeconds();
        UsageFiles.Write(Folder, [At(second)]);
        var path = Assert.Single(Directory.GetFiles(Folder));
        Assert.Equal("usage-v1-2026-12-19.bin", Path.GetFileName(path));
        Assert.Equal((3_723 + 1) * 8, new FileInfo(path).Length);
        Assert.Equal(Both, Slot(second));
        Assert.Equal(default, Slot(second - 1));
    }

    [Fact]
    public void Eight_full_days_take_the_calculated_size()
    {
        UsageFiles.Write(Folder, [.. Enumerable.Range(0, 8).Select(day => At((Today - day + 1) * Day - 1))]);
        Assert.Equal(5_529_600, Directory.GetFiles(Folder).Sum(path => new FileInfo(path).Length));
    }

    [Fact]
    public async Task Samples_are_saved_once_a_minute()
    {
        await Poll(Noon, 59, Both);
        Assert.False(Directory.Exists(Folder));
        await Poll(Noon + 59, 1, Both);
        Assert.Equal(Both, Slot(Noon));
        Assert.Equal(Both, Slot(Noon + 59));
        var length = new FileInfo(FileOf(Today)).Length;
        await Poll(Noon + 60, 59, Both);
        Assert.Equal(length, new FileInfo(FileOf(Today)).Length);
        await Poll(Noon + 119, 1, Both);
        Assert.Equal(length + 480, new FileInfo(FileOf(Today)).Length);
    }

    [Fact]
    public async Task Waiting_samples_are_saved_after_recording_stops()
    {
        await Poll(Noon, 10, Both);
        await Poll(Noon + 10, 50, null);
        Assert.Equal(Both, Slot(Noon + 9));
        Assert.Equal((Day / 2 + 10) * UsageSample.Size, new FileInfo(FileOf(Today)).Length);
    }

    [Fact]
    public async Task A_clock_set_back_does_not_delay_saving()
    {
        await Poll(Noon, 1, Both);
        await Poll(Noon - 3_600, 1, Both);
        Assert.Equal(Both, Slot(Noon));
        Assert.Equal(Both, Slot(Noon - 3_600));
    }

    [Fact]
    public void Save_on_exit_keeps_everything()
    {
        _recorder.Record(Noon, Both);
        _recorder.Record(Noon + 1, Both);
        _recorder.Save();
        Assert.Equal(Both, Slot(Noon + 1));
        Assert.Equal(2, Count(new UsageRecorder(Folder).Read(UsagePeriod.Minutes, Noon + 1)));
    }

    [Fact]
    public void Later_sample_of_the_same_second_wins()
    {
        _recorder.Record(Noon, Both);
        _recorder.Record(Noon, Both with { CpuWatts = 60 });
        Assert.Equal(60, _recorder.Read(UsagePeriod.Minutes, Noon).Summary[UsageMetric.CpuWatts].Statistics.Average);
        _recorder.Save();
        Assert.Equal(60, Slot(Noon).CpuWatts);
        // The clock went back and the second came again.
        _recorder.Record(Noon, Both with { CpuWatts = 30 });
        Assert.Equal(30, _recorder.Read(UsagePeriod.Minutes, Noon).Summary[UsageMetric.CpuWatts].Statistics.Average);
        _recorder.Save();
        Assert.Equal(30, Slot(Noon).CpuWatts);
    }

    [Fact]
    public async Task Second_recorded_again_during_a_write_is_not_lost()
    {
        UsageRecorder? recorder = null;
        var writes = 0;
        recorder = new(Folder, (folder, samples) =>
        {
            UsageFiles.Write(folder, samples);
            // The clock went back while the first write was running.
            if (++writes == 1) recorder!.Record(Noon, Both with { CpuWatts = 60 });
        });
        recorder.Record(Noon, Both);
        recorder.Record(Noon + 1, Both);
        recorder.Save();
        await recorder.Work;
        Assert.Equal(45, Slot(Noon).CpuWatts);
        Assert.Equal(60, recorder.Read(UsagePeriod.Minutes, Noon).Summary[UsageMetric.CpuWatts].Statistics.Average);
        recorder.Save();
        Assert.Equal(60, Slot(Noon).CpuWatts);
        Assert.Equal(Both, Slot(Noon + 1));
    }

    [Fact]
    public void Another_reader_or_writer_does_not_stop_recording()
    {
        UsageFiles.Write(Folder, [At(Noon)]);
        using var other = File.Open(FileOf(Today), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        _recorder.Record(Noon + 1, Both);
        _recorder.Save();
        Assert.False(_recorder.HasWriteError);
        // A new recorder has nothing in memory, so both samples come from the file.
        var reading = new UsageRecorder(Folder).Read(UsagePeriod.Minutes, Noon + 1);
        Assert.False(reading.HasReadError);
        Assert.Equal(2, Count(reading));
    }

    [Fact]
    public void Cleanup_keeps_seven_days_and_foreign_files()
    {
        UsageFiles.Write(Folder, [.. Enumerable.Range(0, 10).Select(day => At((Today - day) * Day))]);
        string[] foreign = ["notes.txt", "usage-v1-2001-02-30.bin", "usage-v1-2001-02-03.bin.bak", "usage-v2-2001-02-03.bin", "usage-v1-2001-2-03x.bin"];
        foreach (var name in foreign) File.WriteAllText(Path.Combine(Folder, name), "");
        UsageFiles.DeleteExpired(Folder, Today);
        var expected = Enumerable.Range(0, 8).Select(day => FileOf(Today - day)).Concat(foreign.Select(name => Path.Combine(Folder, name)));
        Assert.Equal(expected.Order(), Directory.GetFiles(Folder).Order());
    }

    [Fact]
    public async Task Cleanup_runs_at_start_and_on_a_new_day_without_recording()
    {
        UsageFiles.Write(Folder, [At((Today - 8) * Day), At((Today - 7) * Day), At(Today * Day)]);
        await Poll(Noon, 1, null);
        Assert.Equal([FileOf(Today - 7), FileOf(Today)], Directory.GetFiles(Folder).Order());
        await Poll((Today + 1) * Day - 1, 1, null);
        Assert.True(File.Exists(FileOf(Today - 7)));
        await Poll((Today + 1) * Day, 1, null);
        Assert.Equal([FileOf(Today)], Directory.GetFiles(Folder));
    }

    [Fact]
    public void Damaged_files_do_not_hide_other_days()
    {
        UsageFiles.Write(Folder, [At(Noon - 3 * Day), At(Noon - Day), At(Noon)]);
        // Yesterday ends in the middle of a slot: 45 W and 4000 MHz arrived, the RTX values did not.
        using (var file = File.OpenWrite(FileOf(Today - 1)))
        {
            file.Position = file.Length;
            file.Write([45, 0, 160, 15]);
        }
        var noise = new byte[Day * UsageSample.Size + 5];
        new Random(1).NextBytes(noise);
        File.WriteAllBytes(FileOf(Today - 2), noise);
        var reading = _recorder.Read(UsagePeriod.Week, Noon);
        Assert.False(reading.HasReadError);
        Assert.Equal(3, Count(reading));
        Assert.Equal(new(45, 45, 45, 3), reading.Summary[UsageMetric.CpuWatts].Statistics);
    }

    [Fact]
    public void Extra_bytes_after_the_last_slot_are_ignored()
    {
        UsageFiles.Write(Folder, [At(Today * Day - 1)]);
        using (var file = File.OpenWrite(FileOf(Today - 1)))
        {
            file.Position = file.Length;
            file.Write([45, 0, 160, 15, 90, 0, 152, 8]);
        }
        Assert.Equal(1, Count(_recorder.Read(UsagePeriod.Week, Noon)));
    }

    [Fact]
    public void Locked_file_hides_only_its_own_day()
    {
        UsageFiles.Write(Folder, [At(Noon - Day), At(Noon)]);
        using (File.Open(FileOf(Today - 1), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var reading = _recorder.Read(UsagePeriod.Week, Noon);
            Assert.True(reading.HasReadError);
            Assert.Equal(1, Count(reading));
        }
        var retry = _recorder.Read(UsagePeriod.Week, Noon);
        Assert.False(retry.HasReadError);
        Assert.Equal(2, Count(retry));
    }

    [Fact]
    public async Task Write_error_keeps_ten_minutes_and_recovers()
    {
        File.WriteAllText(Folder, "a file where the folder should be");
        await Poll(Noon, 700, Both);
        Assert.True(_recorder.HasWriteError);
        Assert.Equal(600, Count(_recorder.Read(UsagePeriod.Hour, Noon + 699)));
        File.Delete(Folder);
        await Poll(Noon + 700, 60, Both);
        Assert.False(_recorder.HasWriteError);
        Assert.Equal(default, Slot(Noon + 99));
        Assert.Equal(Both, Slot(Noon + 699));
        // Writes what is still waiting. After that nothing is left, so the file must not come back.
        _recorder.Save();
        Assert.Equal(Both, Slot(Noon + 759));
        File.Delete(FileOf(Today));
        await Poll(Noon + 760, 120, null);
        Assert.False(File.Exists(FileOf(Today)));
    }

    [Fact]
    public void Midnight_splits_files_and_reads_back_in_order()
    {
        var midnight = Today * Day;
        for (var offset = -3; offset < 3; offset++) _recorder.Record(midnight + offset, Both with { CpuWatts = (ushort)(50 + offset) });
        _recorder.Save();
        Assert.Equal([FileOf(Today - 1), FileOf(Today)], Directory.GetFiles(Folder).Order());
        var series = _recorder.Read(UsagePeriod.Minutes, midnight + 2).Summary[UsageMetric.CpuWatts];
        var filled = series.Buckets.Where(bucket => !bucket.IsEmpty).ToArray();
        Assert.Equal((midnight - 3, midnight + 2), (filled[0].First, filled[^1].Last));
        Assert.Equal(new(50, 47, 52, 6), series.Statistics);
    }

    [Fact]
    public void Reading_joins_files_and_memory_and_hides_the_future()
    {
        UsageFiles.Write(Folder, [At(Noon - 2, 10), At(Noon - 1, 20), At(Noon + 1, 250)]);
        _recorder.Record(Noon - 1, Both with { CpuWatts = 30 });
        _recorder.Record(Noon, Both with { CpuWatts = 50 });
        _recorder.Record(Noon + 5, Both with { CpuWatts = 250 });
        Assert.Equal(new(30, 10, 50, 3), _recorder.Read(UsagePeriod.Minutes, Noon).Summary[UsageMetric.CpuWatts].Statistics);
        Assert.Equal(20, Slot(Noon - 1).CpuWatts); // reading does not write
    }

    [Fact]
    public void Dense_week_is_read_quickly()
    {
        var first = Noon - UsagePeriod.Week.Length + 1;
        UsageFiles.Write(Folder, [.. Enumerable.Range(0, UsagePeriod.Week.Length).Select(offset => At(first + offset, 40 + offset % 11))]);
        var watch = Stopwatch.StartNew();
        var reading = _recorder.Read(UsagePeriod.Week, Noon);
        watch.Stop();
        Assert.Equal(new(45, 40, 50, UsagePeriod.Week.Length), reading.Summary[UsageMetric.CpuWatts].Statistics);
        Assert.Single(reading.Summary[UsageMetric.GpuMhz].Runs());
        Assert.True(watch.ElapsedMilliseconds < 2_000, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Sample_command_writes_once()
    {
        Assert.True(SampleUsage.Write(Folder, Noon));
        Assert.Equal(60_600, Count(_recorder.Read(UsagePeriod.Week, Noon)));
        var before = Directory.GetFiles(Folder).ToDictionary(path => path, File.GetLastWriteTimeUtc);
        Assert.False(SampleUsage.Write(Folder, Noon + 100));
        Assert.Equal(before, Directory.GetFiles(Folder).ToDictionary(path => path, File.GetLastWriteTimeUtc));
    }

    [Fact]
    public void Preview_and_installed_folders_differ()
    {
        Assert.EndsWith(@"\PowerModes\Preview\usage", UsageFiles.FolderPath(true));
        Assert.EndsWith(@"\PowerModes\usage", UsageFiles.FolderPath(false));
    }
}
