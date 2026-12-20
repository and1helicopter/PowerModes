namespace PowerModes.Core;

public enum FanMode { Auto, Custom, Maximum }

// A curve holds ten fan levels (1..10), not RPM. The firmware fixes the temperature of each point.
public static class FanCurve
{
    public const int Points = 10;
    public const int MaximumLevel = 10;

    // Lenovo Custom mode on 82XT, BIOS LYCN50WW.
    public static IReadOnlyList<int> Rpm { get; } = [1400, 1700, 1900, 2500, 2700, 2900, 3100, 3500, 4500, 5200];
    public static IReadOnlyList<int> CpuTemperatures { get; } = [60, 70, 73, 77, 79, 82, 85, 92, 97, 100];
    public static IReadOnlyList<int> GpuTemperatures { get; } = [48, 55, 58, 60, 65, 77, 79, 82, 89, 100];

    // Close to the firmware's own Quiet mode at high temperature.
    public static IReadOnlyList<int> Minimum { get; } = [1, 1, 1, 1, 2, 3, 4, 6, 8, 10];
    public static IReadOnlyList<int> Default { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

    public static int RpmOf(int level) => Rpm[level - 1];

    public static bool Same(int[]? first, int[]? second) =>
        first is null || second is null ? first == second : first.SequenceEqual(second);

    public static void Validate(FanMode fan, int[]? levels)
    {
        if (!Enum.IsDefined(fan)) throw new ArgumentOutOfRangeException(nameof(fan));
        if (levels is null)
        {
            if (fan == FanMode.Custom) throw new ArgumentOutOfRangeException(nameof(levels));
            return;
        }
        if (levels.Length != Points) throw new ArgumentOutOfRangeException(nameof(levels));
        for (var i = 0; i < Points; i++)
        {
            var lowest = i == 0 ? Minimum[0] : Math.Max(Minimum[i], levels[i - 1]);
            if (levels[i] < lowest || levels[i] > MaximumLevel) throw new ArgumentOutOfRangeException(nameof(levels));
        }
    }

    // Moving a point carries along the points that would otherwise break the rising order.
    public static int[] Move(IReadOnlyList<int> levels, int point, int level)
    {
        var target = Math.Clamp(level, Minimum[point], MaximumLevel);
        return levels.Select((current, i) => i < point ? Math.Min(current, target)
            : i > point ? Math.Max(current, target) : target).ToArray();
    }
}
