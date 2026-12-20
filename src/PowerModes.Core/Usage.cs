using System.Buffers.Binary;

namespace PowerModes.Core;

public enum UsageMetric { CpuWatts, CpuMhz, GpuWatts, GpuMhz }

// One second of readings. 0 means no data.
public readonly record struct UsageSample(ushort CpuWatts, ushort CpuMhz, ushort GpuWatts, ushort GpuMhz)
{
    public const int Size = 8;
    public const int Metrics = 4;
    private const int MaximumWatts = 250;
    private const int MaximumMhz = 10_000;

    public ushort this[UsageMetric metric] => metric switch
    {
        UsageMetric.CpuWatts => CpuWatts,
        UsageMetric.CpuMhz => CpuMhz,
        UsageMetric.GpuWatts => GpuWatts,
        _ => GpuMhz
    };

    // The RTX counts only in the modes that use it. While it sleeps the panels show 0 W, but that is not a measurement.
    public static UsageSample From(Telemetry sensors, PowerMode mode)
    {
        var isRtxActive = mode.UsesRtx() && sensors.NvidiaActive == true;
        return new(Known(sensors.CpuWatts, MaximumWatts), Known(sensors.CpuMhz, MaximumMhz),
            isRtxActive ? Known(sensors.GpuWatts, MaximumWatts) : (ushort)0,
            isRtxActive ? Known(sensors.GpuMhz, MaximumMhz) : (ushort)0);
    }

    private static ushort Known(int? value, int maximum) =>
        value is { } number && number >= 1 && number <= maximum ? (ushort)number : (ushort)0;

    public void Write(Span<byte> slot)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(slot, CpuWatts);
        BinaryPrimitives.WriteUInt16LittleEndian(slot[2..], CpuMhz);
        BinaryPrimitives.WriteUInt16LittleEndian(slot[4..], GpuWatts);
        BinaryPrimitives.WriteUInt16LittleEndian(slot[6..], GpuMhz);
    }

    // One impossible value means that the slot is damaged, so none of its values can be trusted.
    public static UsageSample Read(ReadOnlySpan<byte> slot)
    {
        UsageSample sample = new(BinaryPrimitives.ReadUInt16LittleEndian(slot), BinaryPrimitives.ReadUInt16LittleEndian(slot[2..]),
            BinaryPrimitives.ReadUInt16LittleEndian(slot[4..]), BinaryPrimitives.ReadUInt16LittleEndian(slot[6..]));
        return sample.CpuWatts <= MaximumWatts && sample.GpuWatts <= MaximumWatts
            && sample.CpuMhz <= MaximumMhz && sample.GpuMhz <= MaximumMhz ? sample : default;
    }
}

// All times are whole Unix seconds.
public sealed record UsagePeriod(int Length, int Bucket, int Refresh)
{
    private const int JoinedSeconds = 5;

    public static readonly UsagePeriod Minutes = new(600, 2, 2);
    public static readonly UsagePeriod Hour = new(3_600, 10, 10);
    public static readonly UsagePeriod Day = new(86_400, 240, 60);
    public static readonly UsagePeriod Week = new(604_800, 1_800, 60);
    public static IReadOnlyList<UsagePeriod> All { get; } = [Minutes, Hour, Day, Week];

    // The longest pause between samples that still counts as continuous data.
    public int LongestJoin => Math.Max(JoinedSeconds, Bucket);

    public static bool IsContinuous(long seconds) => seconds <= JoinedSeconds;
}

public readonly record struct UsageBucket(int Count, long Sum, int Minimum, int Maximum, long First, long Last)
{
    public bool IsEmpty => Count == 0;
    public int Average => Count == 0 ? 0 : (int)Math.Round((double)Sum / Count);

    internal UsageBucket Add(long second, int value) => Count == 0
        ? new(1, value, value, value, second, second)
        : new(Count + 1, Sum + value, Math.Min(Minimum, value), Math.Max(Maximum, value), First, second);
}

// Covered is the number of seconds with data.
public readonly record struct UsageStatistics(int Average, int Minimum, int Maximum, int Covered)
{
    public bool IsEmpty => Covered == 0;
}

public sealed class UsageSeries(IReadOnlyList<UsageBucket> buckets, UsageStatistics statistics, int longestJoin)
{
    public IReadOnlyList<UsageBucket> Buckets => buckets;
    public UsageStatistics Statistics => statistics;

    // Indices of buckets that may be drawn as one line. Short buckets may be empty inside a run,
    // because the time between samples decides, not the number of buckets.
    public IEnumerable<IReadOnlyList<int>> Runs()
    {
        List<int> run = [];
        for (var index = 0; index < buckets.Count; index++)
        {
            if (buckets[index].IsEmpty) continue;
            if (run.Count > 0 && buckets[index].First - buckets[run[^1]].Last > longestJoin)
            {
                yield return run;
                run = [];
            }
            run.Add(index);
        }
        if (run.Count > 0) yield return run;
    }
}

// The window is (Now - Period.Length, Now]. FirstBucket is the aligned start of the oldest bucket.
public sealed record UsageSummary(UsagePeriod Period, long Now, long FirstBucket, IReadOnlyList<UsageSeries> Series)
{
    public int BucketCount => Series[0].Buckets.Count;
    public UsageSeries this[UsageMetric metric] => Series[(int)metric];
    public long BucketStart(int index) => FirstBucket + (long)index * Period.Bucket;
}

// Takes samples in ascending order.
public sealed class UsageSummaryBuilder
{
    private readonly UsagePeriod _period;
    private readonly long _now;
    private readonly long _firstBucket;
    private readonly UsageBucket[][] _buckets;
    private readonly UsageBucket[] _totals = new UsageBucket[UsageSample.Metrics];
    private readonly int[] _covered = new int[UsageSample.Metrics];

    public UsageSummaryBuilder(UsagePeriod period, long now)
    {
        _period = period;
        _now = now;
        // Buckets are aligned to Unix time, so the same samples share a bucket while the window moves.
        _firstBucket = Align(FirstSecond, period.Bucket);
        var count = (int)((Align(now, period.Bucket) - _firstBucket) / period.Bucket) + 1;
        _buckets = [.. Enumerable.Range(0, UsageSample.Metrics).Select(_ => new UsageBucket[count])];
    }

    public long FirstSecond => _now - _period.Length + 1;

    private static long Align(long second, int bucket) => second - second % bucket;

    public void Add(long second, UsageSample sample)
    {
        if (second < FirstSecond || second > _now) return;
        var index = (int)((second - _firstBucket) / _period.Bucket);
        for (var metric = 0; metric < UsageSample.Metrics; metric++)
        {
            int value = sample[(UsageMetric)metric];
            if (value == 0) continue;
            var total = _totals[metric];
            if (!total.IsEmpty) _covered[metric] += CoveredBy(second - total.Last);
            _totals[metric] = total.Add(second, value);
            _buckets[metric][index] = _buckets[metric][index].Add(second, value);
        }
    }

    // A sample lasts until the next one, unless the pause is too long to be polling jitter.
    private static int CoveredBy(long secondsToNext) => UsagePeriod.IsContinuous(secondsToNext) ? (int)secondsToNext : 1;

    public UsageSummary Build() => new(_period, _now, _firstBucket, [.. Enumerable.Range(0, UsageSample.Metrics).Select(BuildSeries)]);

    private UsageSeries BuildSeries(int metric)
    {
        var total = _totals[metric];
        UsageStatistics statistics = total.IsEmpty ? default
            : new(total.Average, total.Minimum, total.Maximum, _covered[metric] + 1);
        return new(_buckets[metric], statistics, _period.LongestJoin);
    }
}

public static class UsageAxis
{
    private const int MaximumSteps = 5;
    private const int QuarterHour = 900;

    // Steps of 1, 2 or 5 times a power of ten, at most five of them.
    public static (int Step, int Count) Scale(int maximum)
    {
        for (var power = 1; ; power *= 10)
        {
            foreach (var factor in (ReadOnlySpan<int>)[1, 2, 5])
            {
                var step = factor * power;
                var count = Math.Max(1, (maximum + step - 1) / step);
                if (count <= MaximumSteps) return (step, count);
            }
        }
    }

    // Walks real time and reads the local clock at each point, so a daylight-saving change
    // neither repeats nor loses a day.
    public static List<long> Times(UsagePeriod period, long now, TimeZoneInfo zone)
    {
        List<long> times = [];
        var walk = period.Length <= UsagePeriod.Hour.Length ? 60 : QuarterHour;
        var start = now - period.Length;
        var second = start - start % walk;
        var previous = Local(second, zone);
        while ((second += walk) <= now)
        {
            var local = Local(second, zone);
            if (IsLabelled(period, local, previous)) times.Add(second);
            previous = local;
        }
        return times;
    }

    public static DateTime Local(long second, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(second), zone).DateTime;

    private static bool IsLabelled(UsagePeriod period, DateTime local, DateTime previous)
    {
        if (period == UsagePeriod.Week) return local.Date > previous.Date;
        if (period == UsagePeriod.Day) return local is { Minute: 0 } && local.Hour % 4 == 0;
        return local.Minute % (period == UsagePeriod.Hour ? 10 : 2) == 0;
    }
}
