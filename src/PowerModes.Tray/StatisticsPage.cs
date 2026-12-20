using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow
{
    private const int StatisticsIndex = 8;
    private readonly DispatcherTimer _usageTimer = new();
    private UsagePeriod _usagePeriod = UsagePeriod.Hour;
    private UsageReading? _usage; // stays on screen until the next one is ready
    private TextBlock? _approvalNote;
    private TextBlock? _readNote;
    private TextBlock? _writeNote;
    private UsageBlock[] _usageBlocks = [];
    private int _usageRequest;

    private void StatisticsPage()
    {
        Head(S.Statistics, S.StatisticsHint, new PeriodSelector(_usagePeriod, ChoosePeriod));
        _approvalNote = AddNote(S.StatisticsNvidiaOff, "Muted");
        _readNote = AddNote(S.StatisticsReadFailed, "Danger");
        _writeNote = AddNote(S.StatisticsWriteFailed, "Danger");
        _usageBlocks =
        [
            new(S.PowerChart, new(S.Watt, UsageMetric.CpuWatts, UsageMetric.GpuWatts), emptyMaximum: 100),
            new(S.FrequencyChart, new(S.MHz, UsageMetric.CpuMhz, UsageMetric.GpuMhz), emptyMaximum: 5_000)
        ];
        foreach (var block in _usageBlocks) Page.Children.Add(block);
        // Windows may have changed the time zone since the last visit.
        TimeZoneInfo.ClearCachedData();
        if (_usage != null) ShowUsage(_usage);
        _ = LoadUsage();
    }

    private void ChoosePeriod(UsagePeriod period)
    {
        _usagePeriod = period;
        _ = LoadUsage();
    }

    // Also drops the result of a read that is still running.
    private void StopUsage()
    {
        _usageTimer.Stop();
        _usageRequest++;
    }

    // A minimized window reads nothing.
    private void FollowWindowState()
    {
        StopUsage();
        if (_index == StatisticsIndex && WindowState != WindowState.Minimized) _ = LoadUsage();
    }

    private async Task LoadUsage()
    {
        StopUsage();
        if (_app.Usage is not { } recorder) return; // offline rendering
        var request = _usageRequest;
        var period = _usagePeriod;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var reading = await Task.Run(() => recorder.Read(period, now));
        if (request != _usageRequest) return;
        ShowUsage(reading);
        _usageTimer.Interval = TimeSpan.FromSeconds(period.Refresh);
        _usageTimer.Start();
    }

    private void ShowUsage(UsageReading reading)
    {
        _usage = reading;
        ShowNote(_approvalNote, _app.IsNvidiaUnapproved);
        ShowNote(_readNote, reading.HasReadError);
        ShowNote(_writeNote, _app.Usage?.HasWriteError == true);
        foreach (var block in _usageBlocks) block.Show(reading.Summary, TimeZoneInfo.Local);
    }

    private static void ShowNote(TextBlock? note, bool isNeeded) =>
        note!.Visibility = isNeeded ? Visibility.Visible : Visibility.Collapsed;

    private TextBlock AddNote(string text, string color)
    {
        var note = Ui.Text(text, 13, color);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new(0, 0, 0, 8);
        note.Visibility = Visibility.Collapsed;
        Page.Children.Add(note);
        return note;
    }
}

// What one chart compares: the same quantity for the CPU and the RTX.
internal sealed record ChartMetrics(string Unit, UsageMetric Cpu, UsageMetric Rtx);

// One chart with its readout above and its statistics below. The table is also the legend.
internal sealed class UsageBlock : StackPanel
{
    private readonly TextBlock _readout = Ui.Text("", 12);
    private readonly UsageChart _chart;
    private readonly UsageRow _cpuRow = new("CPU", "CpuSeries");
    private readonly UsageRow _rtxRow = new(UsageText.Rtx, "RtxSeries");
    private readonly ChartMetrics _metrics;

    public UsageBlock(string title, ChartMetrics metrics, int emptyMaximum)
    {
        _metrics = metrics;
        Margin = new(0, 0, 0, 14);
        var caption = Ui.Text(title, 14, bold: true);
        caption.Margin = new(0, 0, 12, 0);
        _readout.HorizontalAlignment = HorizontalAlignment.Right;
        _chart = new(title, metrics, emptyMaximum);
        _chart.ReadoutChanged += () => _readout.Text = _chart.Readout;
        Children.Add(new DockPanel { Children = { caption, _readout } });
        Children.Add(_chart);
        Children.Add(UsageRow.CreateHeader());
        Children.Add(_cpuRow);
        Children.Add(_rtxRow);
    }

    public void Show(UsageSummary summary, TimeZoneInfo zone)
    {
        _chart.Show(summary, zone);
        var cpu = summary[_metrics.Cpu].Statistics;
        var rtx = summary[_metrics.Rtx].Statistics;
        // With no data at all the chart says so, and the table needs no words.
        var isChartEmpty = cpu.IsEmpty && rtx.IsEmpty;
        _cpuRow.Show(cpu, isChartEmpty);
        _rtxRow.Show(rtx, isChartEmpty);
    }
}

// A table row that a screen reader reads as one sentence.
internal sealed class UsageRow : Grid
{
    private const string Nothing = "—";
    private static readonly double[] Widths = [92, 80, 80, 124];
    private readonly string _name;
    private readonly TextBlock[] _cells;

    public UsageRow(string name, string color)
    {
        _name = name;
        Border key = new()
        {
            Width = 14,
            Height = 3, // the page may start between pixels, which takes one away
            Margin = new(0, 0, 8, 0),
            Background = Ui.Brush(color),
            VerticalAlignment = VerticalAlignment.Center
        };
        _cells = Fill(this, Ui.Row(key, Ui.Text(name, 13)), 13, "Ink", [Nothing, Nothing, Nothing, Nothing]);
    }

    public static Grid CreateHeader()
    {
        var header = new Grid();
        Fill(header, new(), 12, "Muted", [S.StatAverage, S.StatMinimum, S.StatMaximum, S.StatCovered]);
        return header;
    }

    private static TextBlock[] Fill(Grid row, FrameworkElement name, double size, string color, string[] texts)
    {
        row.ColumnDefinitions.Add(new());
        row.Children.Add(name);
        var cells = new TextBlock[Widths.Length];
        for (var index = 0; index < Widths.Length; index++)
        {
            row.ColumnDefinitions.Add(new() { Width = new(Widths[index]) });
            var cell = Ui.Text(texts[index], size, color);
            cell.HorizontalAlignment = HorizontalAlignment.Right;
            SetColumn(cell, index + 1);
            row.Children.Add(cell);
            cells[index] = cell;
        }
        return cells;
    }

    public void Show(UsageStatistics statistics, bool isChartEmpty)
    {
        var texts = statistics.IsEmpty
            ? [isChartEmpty ? Nothing : S.NoData, Nothing, Nothing, Nothing]
            : new[]
            {
                statistics.Average.ToString(S.Culture),
                statistics.Minimum.ToString(S.Culture),
                statistics.Maximum.ToString(S.Culture),
                UsageText.Duration(statistics.Covered)
            };
        for (var index = 0; index < texts.Length; index++) _cells[index].Text = texts[index];
        Ui.Label(this, UsageText.Describe(_name, statistics));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(UsageRow row) : FrameworkElementAutomationPeer(row)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.DataItem;
        protected override string GetClassNameCore() => nameof(UsageRow);
        protected override List<AutomationPeer>? GetChildrenCore() => null;
    }
}

// One radio group: Tab reaches the selected period, the arrows move the selection.
internal sealed class PeriodSelector : Border
{
    private readonly RadioButton[] _buttons;

    public PeriodSelector(UsagePeriod selected, Action<UsagePeriod> choose)
    {
        Background = Ui.Brush("Base");
        BorderBrush = Ui.Brush("Line");
        BorderThickness = new(1);
        CornerRadius = new(7);
        Padding = new(2);
        VerticalAlignment = VerticalAlignment.Center;
        Ui.Label(this, S.StatisticsPeriod);
        _buttons = [.. UsagePeriod.All.Select(period => CreateButton(period, period == selected, choose))];
        Child = Ui.Row(_buttons);
    }

    private static RadioButton CreateButton(UsagePeriod period, bool isSelected, Action<UsagePeriod> choose)
    {
        var button = new RadioButton
        {
            Content = UsageText.PeriodName(period),
            IsChecked = isSelected,
            Style = Ui.Resource<Style>("Segment")
        };
        button.Checked += (_, _) => choose(period);
        return button;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var step = e.Key switch
        {
            Key.Left or Key.Up => -1,
            Key.Right or Key.Down => 1,
            _ => 0
        };
        if (step == 0) return;
        e.Handled = true;
        var current = Array.FindIndex(_buttons, button => button.IsChecked == true);
        var next = _buttons[(current + step + _buttons.Length) % _buttons.Length];
        next.IsChecked = true;
        next.Focus();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(PeriodSelector selector) : FrameworkElementAutomationPeer(selector)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(PeriodSelector);
    }
}

// Localized texts for the statistics page. Times use the 24-hour clock in both languages.
internal static class UsageText
{
    public const string Rtx = "RTX 4060";
    private const string Minutes = "HH:mm";
    private const string Seconds = "HH:mm:ss";
    private const string Date = "d MMM";

    public static string PeriodName(UsagePeriod period)
    {
        if (period == UsagePeriod.Minutes) return S.PeriodMinutes;
        if (period == UsagePeriod.Hour) return S.PeriodHour;
        return period == UsagePeriod.Day ? S.PeriodDay : S.PeriodWeek;
    }

    public static string Duration(int seconds) => seconds switch
    {
        < 60 => Locale.Format(S.DurationSeconds, seconds),
        < 3_600 => Locale.Format(S.DurationMinutes, seconds / 60),
        _ => Locale.Format(S.DurationHours, seconds / 3_600, seconds % 3_600 / 60)
    };

    public static string Describe(string name, UsageStatistics statistics) => statistics.IsEmpty
        ? $"{name}: {S.NoData}"
        : $"{name}: {S.StatAverage} {statistics.Average}, {S.StatMinimum} {statistics.Minimum}, "
            + $"{S.StatMaximum} {statistics.Maximum}, {S.StatCovered} {Duration(statistics.Covered)}";

    public static string ChartName(string title, UsageSummary summary, ChartMetrics metrics) =>
        $"{title}. {PeriodName(summary.Period)}. {Describe("CPU", summary[metrics.Cpu].Statistics)}. "
            + Describe(Rtx, summary[metrics.Rtx].Statistics);

    public static string AxisTime(UsagePeriod period, long second, TimeZoneInfo zone) =>
        Format(second, period == UsagePeriod.Week ? Date : Minutes, zone);

    public static string Readout(UsageSummary summary, int index, TimeZoneInfo zone, ChartMetrics metrics) =>
        Locale.Format(S.StatReadout, BucketTime(summary, index, zone),
            Range(summary[metrics.Cpu].Buckets[index], metrics.Unit), Range(summary[metrics.Rtx].Buckets[index], metrics.Unit));

    private static string Range(UsageBucket bucket, string unit) => bucket.IsEmpty
        ? S.NoData : Locale.Format(S.StatRange, bucket.Average, unit, bucket.Minimum, bucket.Maximum);

    private static string BucketTime(UsageSummary summary, int index, TimeZoneInfo zone)
    {
        var start = summary.BucketStart(index);
        if (summary.Period.Length <= UsagePeriod.Hour.Length) return Format(start, Seconds, zone);
        var range = $"{Format(start, Minutes, zone)}–{Format(start + summary.Period.Bucket, Minutes, zone)}";
        return summary.Period == UsagePeriod.Week ? $"{Format(start, Date, zone)} {range}" : range;
    }

    private static string Format(long second, string format, TimeZoneInfo zone) =>
        UsageAxis.Local(second, zone).ToString(format, S.Culture);
}
