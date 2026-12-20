using PowerModes.Core;
using PowerModes.Tray;

namespace PowerModes.Tests;

[Collection(LocalizationTests.SharedLanguage)]
public sealed class UsageTests : IDisposable
{
    private const long End = 1_797_700_000;
    private static readonly UsageSample Both = new(45, 4000, 90, 2200);

    public UsageTests() => Locale.Apply("en");
    public void Dispose() => Locale.Apply("ru");

    private static UsageSummary Summarize(UsagePeriod period, long now, params (long Second, UsageSample Sample)[] samples)
    {
        var builder = new UsageSummaryBuilder(period, now);
        foreach (var (second, sample) in samples) builder.Add(second, sample);
        return builder.Build();
    }

    private static int RunCount(UsageSummary summary, UsageMetric metric = UsageMetric.CpuWatts) => summary[metric].Runs().Count();

    [Fact]
    public void Slot_holds_four_little_endian_numbers()
    {
        var slot = new byte[UsageSample.Size];
        new UsageSample(0x12, 0x1234, 0x56, 0x0789).Write(slot);
        Assert.Equal([0x12, 0, 0x34, 0x12, 0x56, 0, 0x89, 0x07], slot);
        Assert.Equal(new(0x12, 0x1234, 0x56, 0x0789), UsageSample.Read(slot));
    }

    [Theory]
    [InlineData(null, null, 0, 0)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(-5, -5, 0, 0)]
    [InlineData(1, 1, 1, 1)]
    [InlineData(250, 10_000, 250, 10_000)]
    [InlineData(251, 10_001, 0, 0)]
    [InlineData(65_537, 65_537, 0, 0)]
    public void Only_plausible_values_are_stored(int? watts, int? mhz, int expectedWatts, int expectedMhz)
    {
        var sample = UsageSample.From(new(CpuWatts: watts, CpuMhz: mhz, NvidiaActive: true, GpuWatts: watts, GpuMhz: mhz), PowerMode.Game);
        Assert.Equal((expectedWatts, expectedMhz), (sample.CpuWatts, sample.CpuMhz));
        Assert.Equal((expectedWatts, expectedMhz), (sample.GpuWatts, sample.GpuMhz));
    }

    [Theory]
    [InlineData(PowerMode.Game, true, true)]
    [InlineData(PowerMode.Max, true, true)]
    [InlineData(PowerMode.Game, false, false)]
    [InlineData(PowerMode.Game, null, false)]
    [InlineData(PowerMode.Medium, true, false)]
    [InlineData(PowerMode.Idle, true, false)]
    public void Rtx_values_need_an_active_card_in_an_rtx_mode(PowerMode mode, bool? isActive, bool isStored)
    {
        Telemetry sensors = new(CpuWatts: 10, CpuMhz: 2000, NvidiaActive: isActive, GpuWatts: 95, GpuMhz: 2100);
        UsageSample expected = isStored ? new(10, 2000, 95, 2100) : new(10, 2000, 0, 0);
        Assert.Equal(expected, UsageSample.From(sensors, mode));
    }

    [Theory]
    [InlineData(251, 4000)]
    [InlineData(45, 10_001)]
    public void Damaged_slot_is_ignored_as_a_whole(int watts, int mhz)
    {
        var slot = new byte[UsageSample.Size];
        (Both with { GpuWatts = (ushort)watts, CpuMhz = (ushort)mhz }).Write(slot);
        Assert.Equal(default, UsageSample.Read(slot));
    }

    public static TheoryData<int> PeriodIndices => [0, 1, 2, 3];

    [Theory]
    [MemberData(nameof(PeriodIndices))]
    public void Window_and_buckets_have_exact_edges(int index)
    {
        var period = UsagePeriod.All[index];
        var first = End - period.Length + 1;
        var summary = Summarize(period, End, (first - 1, Both), (first, Both), (End, Both), (End + 1, Both));
        var series = summary[UsageMetric.CpuWatts];
        Assert.Equal(2, series.Buckets.Sum(bucket => bucket.Count));
        Assert.Equal(0, summary.FirstBucket % period.Bucket);
        Assert.Equal(first, series.Buckets[0].First);
        Assert.Equal(End, series.Buckets[^1].Last);
        Assert.InRange(End, summary.BucketStart(summary.BucketCount - 1), summary.BucketStart(summary.BucketCount) - 1);
        Assert.InRange(summary.BucketCount, 300, 361);
    }

    [Fact]
    public void Bucket_edges_do_not_move_with_the_window()
    {
        (long, UsageSample)[] samples = [(End - 25, Both), (End - 24, Both with { CpuWatts = 60 })];
        var before = Summarize(UsagePeriod.Hour, End, samples);
        var after = Summarize(UsagePeriod.Hour, End + 7, samples);
        Assert.Equal(before[UsageMetric.CpuWatts].Buckets.Where(bucket => !bucket.IsEmpty),
            after[UsageMetric.CpuWatts].Buckets.Where(bucket => !bucket.IsEmpty));
    }

    [Fact]
    public void Bucket_keeps_minimum_average_maximum_and_times()
    {
        var start = End - End % 10 - 20;
        var summary = Summarize(UsagePeriod.Hour, End, (start, Both with { CpuWatts = 10 }),
            (start + 3, Both with { CpuWatts = 60 }), (start + 9, Both with { CpuWatts = 21 }), (start + 10, Both));
        var bucket = summary[UsageMetric.CpuWatts].Buckets[(int)((start - summary.FirstBucket) / 10)];
        Assert.Equal((10, 30, 60), (bucket.Minimum, bucket.Average, bucket.Maximum));
        Assert.Equal((start, start + 9), (bucket.First, bucket.Last));
    }

    [Fact]
    public void Peak_of_one_second_stays_visible_in_the_week()
    {
        var week = SampleUsage.Summarize(UsagePeriod.Week, End);
        int[] expected = [65, 5100, 140, 2600];
        var index = (int)((End - 178_200 - week.FirstBucket) / UsagePeriod.Week.Bucket);
        Assert.Equal(expected, week.Series.Select(series => series.Buckets[index].Maximum));
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(6, 2)]
    public void Ten_minutes_join_samples_up_to_five_seconds_apart(int distance, int runs) =>
        Assert.Equal(runs, RunCount(Summarize(UsagePeriod.Minutes, End, (End - 100, Both), (End - 100 + distance, Both))));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void One_empty_bucket_breaks_the_line(int index)
    {
        var period = UsagePeriod.All[index];
        var start = End - End % period.Bucket - 5 * period.Bucket;
        (long, UsageSample)[] joined = [(start, Both), (start + period.Bucket, Both)];
        Assert.Equal(1, RunCount(Summarize(period, End, joined)));
        // The last second of one bucket and the first second after an empty one.
        (long, UsageSample)[] broken = [(start + period.Bucket - 1, Both), (start + 2 * period.Bucket, Both)];
        Assert.Equal(2, RunCount(Summarize(period, End, broken)));
    }

    [Fact]
    public void Rtx_gap_does_not_break_the_cpu_line()
    {
        var samples = Enumerable.Range(0, 60).Select(offset => (End - 60 + offset,
            offset is >= 20 and < 40 ? Both with { GpuWatts = 0, GpuMhz = 0 } : Both)).ToArray();
        var summary = Summarize(UsagePeriod.Minutes, End, samples);
        Assert.Equal(1, RunCount(summary));
        Assert.Equal(1, RunCount(summary, UsageMetric.CpuMhz));
        Assert.Equal(2, RunCount(summary, UsageMetric.GpuWatts));
        Assert.Equal(2, RunCount(summary, UsageMetric.GpuMhz));
    }

    [Fact]
    public void Covered_time_bridges_polling_jitter_only()
    {
        // 1 + 5 seconds to the next samples, then a long pause that counts as 1, then the last sample.
        var summary = Summarize(UsagePeriod.Minutes, End, (End - 60, Both), (End - 59, Both), (End - 54, Both), (End - 48, Both));
        Assert.Equal(8, summary[UsageMetric.CpuWatts].Statistics.Covered);
    }

    [Fact]
    public void No_samples_give_empty_statistics()
    {
        var summary = Summarize(UsagePeriod.Day, End);
        Assert.All(summary.Series, series => Assert.True(series.Statistics.IsEmpty));
        Assert.All(summary.Series, series => Assert.Empty(series.Runs()));
    }

    [Fact]
    public void Sample_week_has_the_agreed_statistics()
    {
        var minutes = SampleUsage.Summarize(UsagePeriod.Minutes, End);
        Assert.Equal(new(45, 40, 50, 600), minutes[UsageMetric.CpuWatts].Statistics);
        Assert.Equal(new(90, 80, 100, 600), minutes[UsageMetric.GpuWatts].Statistics);

        static (int, int) Covered(UsagePeriod period)
        {
            var summary = SampleUsage.Summarize(period, End);
            Assert.Equal(summary[UsageMetric.CpuWatts].Statistics.Covered, summary[UsageMetric.CpuMhz].Statistics.Covered);
            Assert.Equal(summary[UsageMetric.GpuWatts].Statistics.Covered, summary[UsageMetric.GpuMhz].Statistics.Covered);
            return (summary[UsageMetric.CpuWatts].Statistics.Covered, summary[UsageMetric.GpuWatts].Statistics.Covered);
        }
        Assert.Equal((3_000, 2_700), Covered(UsagePeriod.Hour));
        Assert.Equal((6_600, 6_300), Covered(UsagePeriod.Day));
        Assert.Equal((60_600, 60_300), Covered(UsagePeriod.Week));
        var week = SampleUsage.Summarize(UsagePeriod.Week, End);
        Assert.Equal([65, 5100, 140, 2600], week.Series.Select(series => series.Statistics.Maximum));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(5, 1, 5)]
    [InlineData(6, 2, 3)]
    [InlineData(50, 10, 5)]
    [InlineData(51, 20, 3)]
    [InlineData(100, 20, 5)]
    [InlineData(140, 50, 3)]
    [InlineData(250, 50, 5)]
    [InlineData(5100, 2000, 3)]
    [InlineData(10_000, 2000, 5)]
    public void Axis_ends_at_a_round_number(int maximum, int step, int count) =>
        Assert.Equal((step, count), UsageAxis.Scale(maximum));

    private static string[] Labels(UsagePeriod period, DateTimeOffset now, TimeZoneInfo zone) =>
        [.. UsageAxis.Times(period, now.ToUnixTimeSeconds(), zone).Select(time => UsageText.AxisTime(period, time, zone))];

    [Fact]
    public void Axis_times_are_round_local_times()
    {
        // 5:45 ahead of UTC, so round UTC times would be wrong.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu");
        var now = new DateTimeOffset(2026, 12, 19, 14, 3, 30, zone.BaseUtcOffset);
        Assert.Equal(["13:54", "13:56", "13:58", "14:00", "14:02"], Labels(UsagePeriod.Minutes, now, zone));
        Assert.Equal(["13:10", "13:20", "13:30", "13:40", "13:50", "14:00"], Labels(UsagePeriod.Hour, now, zone));
        Assert.Equal(["16:00", "20:00", "00:00", "04:00", "08:00", "12:00"], Labels(UsagePeriod.Day, now, zone));
    }

    [Theory]
    [InlineData("Europe/Berlin", 3, 29)]
    [InlineData("Europe/Berlin", 10, 25)]
    // Clocks change at midnight here: one day has no 00:00 and another has it twice.
    [InlineData("Atlantic/Azores", 3, 29)]
    [InlineData("Atlantic/Azores", 10, 25)]
    public void Week_has_every_local_day_once_across_a_clock_change(string zoneName, int month, int day)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
        var changeDay = new DateTime(2026, month, day);
        var noon = changeDay.AddDays(2).AddHours(12);
        Assert.NotEqual(zone.GetUtcOffset(changeDay.AddDays(-1)), zone.GetUtcOffset(noon));
        var now = new DateTimeOffset(noon, zone.GetUtcOffset(noon));
        var times = UsageAxis.Times(UsagePeriod.Week, now.ToUnixTimeSeconds(), zone);
        var expected = Enumerable.Range(-4, 7).Select(offset => changeDay.AddDays(offset));
        Assert.Equal(expected, times.Select(time => UsageAxis.Local(time, zone).Date));
    }

    [Fact]
    public void Readout_names_time_average_and_range()
    {
        ChartMetrics power = new(Strings.Watt, UsageMetric.CpuWatts, UsageMetric.GpuWatts);
        var now = new DateTimeOffset(2026, 12, 19, 14, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        string Read(UsagePeriod period, params (long, UsageSample)[] samples)
        {
            var summary = Summarize(period, now, samples);
            var index = (int)((now - 7_200 % period.Length - summary.FirstBucket) / period.Bucket);
            return UsageText.Readout(summary, index, TimeZoneInfo.Utc, power);
        }
        Assert.Equal("14:00:00 · CPU 45 W (45–45) · RTX 90 W (90–90)", Read(UsagePeriod.Hour, (now, Both)));
        Assert.Equal("12:00–12:04 · CPU 45 W (45–45) · RTX no data", Read(UsagePeriod.Day, (now - 7_200, Both with { GpuWatts = 0 })));
        Assert.Equal("19 Dec 12:00–12:30 · CPU no data · RTX no data", Read(UsagePeriod.Week));
    }

    [Theory]
    [InlineData(59, "59 s", "59 с")]
    [InlineData(60, "1 min", "1 мин")]
    [InlineData(3_599, "59 min", "59 мин")]
    [InlineData(60_659, "16 h 50 min", "16 ч 50 мин")]
    public void Durations_round_down(int seconds, string english, string russian)
    {
        Assert.Equal(english, UsageText.Duration(seconds));
        Locale.Apply("ru");
        Assert.Equal(russian, UsageText.Duration(seconds));
    }
}
