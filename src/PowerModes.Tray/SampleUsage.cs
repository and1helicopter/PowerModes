using System.Diagnostics;

namespace PowerModes.Tray;

// A week with known sessions, gaps and one peak, for tests, pictures and manual checks.
internal static class SampleUsage
{
    private const int Day = 86_400;
    private const int SessionLength = 10_800;
    private const int PeakAge = 178_200;
    private static readonly int[] SessionDays = [1, 2, 4, 5, 6];

    public static IEnumerable<KeyValuePair<long, UsageSample>> Week(long end)
    {
        for (var age = UsagePeriod.Week.Length - 1; age >= 0; age--)
        {
            var second = end - age;
            var sample = At(age, (int)(second % 11));
            if (sample != default) yield return new(second, sample);
        }
    }

    private static UsageSample At(int age, int wave)
    {
        if (age == PeakAge) return new(65, 5100, 140, 2600);
        var isLatest = age < 7_200 && age is not (>= 1_200 and < 1_800);
        var isSession = SessionDays.Contains(age / Day) && age % Day < SessionLength;
        if (!isLatest && !isSession) return default;
        UsageSample sample = new((ushort)(40 + wave), (ushort)(3800 + 40 * wave), (ushort)(80 + 2 * wave), (ushort)(2000 + 40 * wave));
        return age is >= 2_400 and < 2_700 ? sample with { GpuWatts = 0, GpuMhz = 0 } : sample;
    }

    public static UsageSummary Summarize(UsagePeriod period, long end)
    {
        var builder = new UsageSummaryBuilder(period, end);
        foreach (var (second, sample) in Week(end)) builder.Add(second, sample);
        return builder.Build();
    }

    // False when the folder already has recorded files or cannot be written.
    public static bool Write(string folder, long end)
    {
        try
        {
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, UsageFiles.Pattern).Any()) return false;
            UsageFiles.Write(folder, [.. Week(end)]);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
            return false;
        }
    }
}
