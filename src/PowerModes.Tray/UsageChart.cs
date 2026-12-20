using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;

namespace PowerModes.Tray;

// CPU and RTX over time on one axis: a band from minimum to maximum under a line of averages.
// The mouse or the arrow keys select a bucket, and Readout describes it.
internal sealed class UsageChart : FrameworkElement
{
    private const double PlotHeight = 120;
    private const double PlotTop = 10;
    private const double Gutter = 38;
    private const double RightMargin = 8;
    private const double TimeHeight = 20;
    private const double TextSize = 12;
    private const double LabelGap = 6;
    private const double LineWidth = 2;
    private const double DotRadius = 2;
    private const double BandOpacity = 0.35;
    private const int PageBuckets = 10;

    private readonly string _title;
    private readonly ChartMetrics _metrics;
    private readonly int _emptyMaximum;
    private readonly (UsageMetric Metric, SolidColorBrush Line, SolidColorBrush Band)[] _lines;
    private UsageSummary? _summary;
    private TimeZoneInfo _zone = TimeZoneInfo.Local;
    private int _step;
    private int _steps;
    private Point _mouse;
    private double? _mouseX; // null while the keyboard decides
    private long? _keyboardTime; // a time, not an index, so that it stays in place while data moves

    public UsageChart(string title, ChartMetrics metrics, int emptyMaximum)
    {
        _title = title;
        _metrics = metrics;
        _emptyMaximum = emptyMaximum;
        _lines = [CreateLine(metrics.Cpu, "CpuSeries"), CreateLine(metrics.Rtx, "RtxSeries")];
        Height = PlotTop + PlotHeight + TimeHeight;
        Focusable = true;
        FocusVisualStyle = null; // OnRender draws the focus border
        AutomationProperties.SetHelpText(this, S.ChartHelp);
        Ui.Label(this, title);
    }

    public event Action? ReadoutChanged;

    public string Readout { get; private set; } = "";

    private double PlotWidth => Math.Max(1, ActualWidth - Gutter - RightMargin);
    private bool IsEmpty => _lines.All(line => _summary![line.Metric].Statistics.IsEmpty);

    private static (UsageMetric, SolidColorBrush, SolidColorBrush) CreateLine(UsageMetric metric, string color)
    {
        var line = Ui.Brush(color);
        var band = new SolidColorBrush(line.Color) { Opacity = BandOpacity };
        band.Freeze();
        return (metric, line, band);
    }

    public void Show(UsageSummary summary, TimeZoneInfo zone)
    {
        // Another period starts at its newest bucket again.
        if (_keyboardTime != null && _summary?.Period != summary.Period) _keyboardTime = summary.BucketStart(summary.BucketCount - 1);
        _summary = summary;
        _zone = zone;
        var maximum = _lines.Max(line => summary[line.Metric].Statistics.Maximum);
        (_step, _steps) = UsageAxis.Scale(maximum == 0 ? _emptyMaximum : maximum);
        Ui.Label(this, UsageText.ChartName(_title, summary, _metrics));
        UpdateReadout();
    }

    private void UpdateReadout()
    {
        Readout = CursorIndex() is { } index ? UsageText.Readout(_summary!, index, _zone, _metrics) : "";
        InvalidateVisual();
        ReadoutChanged?.Invoke();
    }

    private int? CursorIndex()
    {
        if (_summary == null) return null;
        if (_mouseX is { } x) return IndexAt(SecondAt(x));
        return _keyboardTime is { } time ? IndexAt(time) : null;
    }

    private int IndexAt(double second) =>
        (int)Math.Clamp(Math.Floor((second - _summary!.FirstBucket) / _summary.Period.Bucket), 0, _summary.BucketCount - 1);

    private double SecondAt(double x) =>
        _summary!.Now - _summary.Period.Length * (1 - Math.Clamp((x - Gutter) / PlotWidth, 0, 1));

    private double X(double second) =>
        Gutter + PlotWidth * Math.Clamp(1 - (_summary!.Now - second) / _summary.Period.Length, 0, 1);

    private double BucketX(int index) => X(_summary!.BucketStart(index) + _summary.Period.Bucket / 2.0);

    private double Y(double value) => PlotTop + PlotHeight * (1 - value / (_step * _steps));

    protected override void OnRender(DrawingContext drawing)
    {
        // Makes the whole area react to the mouse, not only the lines.
        drawing.DrawRectangle(Brushes.Transparent, null, new(RenderSize));
        if (_summary != null)
        {
            DrawValueAxis(drawing);
            DrawTimeAxis(drawing);
            if (IsEmpty) DrawEmpty(drawing);
            else DrawData(drawing);
            DrawCursor(drawing);
        }
        if (!IsKeyboardFocused) return;
        Rect border = new(0.5, 0.5, Math.Max(0, ActualWidth - 1), ActualHeight - 1);
        drawing.DrawRoundedRectangle(null, new(Ui.Brush("Accent"), 1), border, 5, 5);
    }

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    // One logical pixel, rounded to whole device pixels.
    private double Hairline => Math.Max(1, Math.Round(PixelsPerDip)) / PixelsPerDip;

    private double Snap(double position) => Math.Round(position * PixelsPerDip) / PixelsPerDip;

    private FormattedText Text(string text) => new(text, S.Culture, FlowDirection.LeftToRight,
        new("Segoe UI"), TextSize, Ui.Brush("Muted"), null, TextFormattingMode.Display, PixelsPerDip);

    private void DrawValueAxis(DrawingContext drawing)
    {
        for (var index = 0; index <= _steps; index++)
        {
            var y = Y(index * _step);
            drawing.DrawRectangle(Ui.Brush("Line"), null, new(Gutter, Snap(y), PlotWidth, Hairline));
            var label = Text((index * _step).ToString(S.Culture));
            drawing.DrawText(label, new(Gutter - LabelGap - label.Width, y - label.Height / 2));
        }
    }

    private void DrawTimeAxis(DrawingContext drawing)
    {
        var free = 0.0;
        foreach (var time in UsageAxis.Times(_summary!.Period, _summary.Now, _zone))
        {
            var label = Text(UsageText.AxisTime(_summary.Period, time, _zone));
            var left = X(time) - label.Width / 2;
            if (left < free || left + label.Width > ActualWidth) continue;
            drawing.DrawText(label, new(left, PlotTop + PlotHeight + 3));
            free = left + label.Width + LabelGap;
        }
    }

    private void DrawEmpty(DrawingContext drawing)
    {
        var text = Text(S.StatisticsEmpty);
        Point corner = new(Gutter + (PlotWidth - text.Width) / 2, PlotTop + (PlotHeight - text.Height) / 2);
        // Keeps the grid lines away from the text.
        drawing.DrawRectangle(Ui.Brush("Panel"), null, new(corner.X - LabelGap, corner.Y, text.Width + 2 * LabelGap, text.Height));
        drawing.DrawText(text, corner);
    }

    private void DrawCursor(DrawingContext drawing)
    {
        if (CursorIndex() is not { } index) return;
        drawing.DrawRectangle(Ui.Brush("Muted"), null, new(Snap(BucketX(index)), PlotTop, Hairline, PlotHeight));
    }

    private void DrawData(DrawingContext drawing)
    {
        // Half a line may stand out where a value touches an edge.
        Rect area = new(Gutter, PlotTop - LineWidth, PlotWidth, PlotHeight + 2 * LineWidth);
        drawing.PushClip(new RectangleGeometry(area));
        foreach (var line in _lines) DrawBand(drawing, _summary![line.Metric], line.Band);
        foreach (var line in _lines) DrawAverage(drawing, _summary![line.Metric], line.Line);
        drawing.Pop();
    }

    private void DrawBand(DrawingContext drawing, UsageSeries series, Brush fill)
    {
        foreach (var run in series.Runs())
        {
            var edges = run.Select(index => BandEdge(series, index)).ToArray();
            if (edges.Length == 1)
            {
                var (x, top, bottom) = edges[0];
                drawing.DrawRectangle(fill, null, new(x - LineWidth / 2, top, LineWidth, bottom - top));
                continue;
            }
            var upper = edges.Select(edge => new Point(edge.X, edge.Top));
            var lower = edges.Reverse().Select(edge => new Point(edge.X, edge.Bottom));
            drawing.DrawGeometry(fill, null, CreatePath([.. upper, .. lower], isFilled: true));
        }
    }

    private (double X, double Top, double Bottom) BandEdge(UsageSeries series, int index)
    {
        var bucket = series.Buckets[index];
        var top = Y(bucket.Maximum);
        return (BucketX(index), top, Math.Max(Y(bucket.Minimum), top + 1));
    }

    private void DrawAverage(DrawingContext drawing, UsageSeries series, Brush color)
    {
        Pen pen = new(color, LineWidth)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        foreach (var run in series.Runs())
        {
            var points = run.Select(index => new Point(BucketX(index), Y(series.Buckets[index].Average))).ToArray();
            if (points.Length == 1) drawing.DrawEllipse(color, null, points[0], DotRadius, DotRadius);
            else drawing.DrawGeometry(null, pen, CreatePath(points, isFilled: false));
        }
    }

    private static StreamGeometry CreatePath(Point[] points, bool isFilled)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled, isClosed: isFilled);
            context.PolyLineTo(points[1..], isStroked: !isFilled, isSmoothJoin: true);
        }
        geometry.Freeze();
        return geometry;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        // WPF repeats the event after a layout change. That must not take the cursor from the keyboard.
        if (position == _mouse) return;
        _mouse = position;
        _mouseX = position.X;
        MoveCursor();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = default;
        _mouseX = null;
        MoveCursor();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (_summary != null) _keyboardTime = _summary.BucketStart(_summary.BucketCount - 1);
        MoveCursor();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _keyboardTime = null;
        MoveCursor();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_summary == null) return;
        var last = _summary.BucketCount - 1;
        var current = CursorIndex() ?? last;
        int? target = e.Key switch
        {
            Key.Left => current - 1,
            Key.Right => current + 1,
            Key.PageUp => current - PageBuckets,
            Key.PageDown => current + PageBuckets,
            Key.Home => 0,
            Key.End => last,
            _ => null
        };
        if (target == null) return;
        // Handled even at an edge, so the page does not scroll.
        e.Handled = true;
        _mouseX = null;
        _keyboardTime = _summary.BucketStart(Math.Clamp(target.Value, 0, last));
        MoveCursor();
    }

    private void MoveCursor()
    {
        UpdateReadout();
        if (UIElementAutomationPeer.FromElement(this) is Peer peer) peer.AnnounceReadout();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(UsageChart chart) : FrameworkElementAutomationPeer(chart), IValueProvider
    {
        private string _announced = "";

        public string Value => chart.Readout;
        public bool IsReadOnly => true;

        public void SetValue(string value) => throw new InvalidOperationException();

        protected override string GetClassNameCore() => nameof(UsageChart);

        public override object GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

        public void AnnounceReadout()
        {
            if (Value == _announced) return;
            var previous = _announced;
            _announced = Value;
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, previous, _announced);
        }
    }
}
