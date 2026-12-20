using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;

namespace PowerModes.Tray;

// Ten sliders, one per firmware temperature point. Each shows its RPM and the CPU and RTX temperatures below.
internal sealed class FanCurveEditor : DockPanel
{
    private const double SliderHeight = 104;
    private const double LegendWidth = 46;
    private readonly PointSlider[] _sliders = new PointSlider[FanCurve.Points];
    private readonly TextBlock[] _speeds = new TextBlock[FanCurve.Points];
    private int[] _levels;
    private bool _isUpdating;

    public event Action? Changed;

    public int[] Levels => [.. _levels];

    public FanCurveEditor(int[] levels)
    {
        _levels = [.. levels];
        Margin = new(0, 8, 0, 10);
        var legend = Column(Caption(S.FanSpeedUnit), new Border { Height = SliderHeight }, Caption("CPU"), Caption("RTX"));
        legend.Width = LegendWidth;
        SetDock(legend, Dock.Left);
        Children.Add(legend);

        var columns = new UniformGrid { Rows = 1, Columns = FanCurve.Points };
        for (var point = 0; point < FanCurve.Points; point++) columns.Children.Add(CreatePoint(point));
        Children.Add(columns);
        Show();
    }

    private StackPanel CreatePoint(int point)
    {
        var slider = new PointSlider { Height = SliderHeight, Value = _levels[point] };
        Ui.Label(slider, Locale.Format(S.FanPoint, FanCurve.CpuTemperatures[point], FanCurve.GpuTemperatures[point]));
        slider.ValueChanged += (_, _) => Move(point, (int)Math.Round(slider.Value));
        _sliders[point] = slider;

        var speed = Caption("", "Ink");
        speed.FontFamily = Ui.Resource<FontFamily>("Numbers");
        _speeds[point] = speed;
        return Column(speed, slider, Caption($"{FanCurve.CpuTemperatures[point]}°"), Caption($"{FanCurve.GpuTemperatures[point]}°"));
    }

    private void Move(int point, int level)
    {
        if (_isUpdating) return;
        var levels = FanCurve.Move(_levels, point, level);
        var isChanged = !FanCurve.Same(levels, _levels);
        _levels = levels;
        // Also returns a slider that was dragged below its minimum.
        Show();
        if (isChanged) Changed?.Invoke();
    }

    private void Show()
    {
        _isUpdating = true;
        for (var point = 0; point < FanCurve.Points; point++)
        {
            var isDefault = _levels[point] == FanCurve.Default[point];
            _sliders[point].Value = _levels[point];
            _sliders[point].Foreground = Ui.Brush(isDefault ? "Muted" : "Accent");
            _speeds[point].Text = FanCurve.RpmOf(_levels[point]).ToString();
            _speeds[point].Foreground = Ui.Brush(isDefault ? "Ink" : "Accent");
        }
        _isUpdating = false;
    }

    private static StackPanel Column(params UIElement[] rows)
    {
        var column = new StackPanel();
        foreach (var row in rows) column.Children.Add(row);
        return column;
    }

    private static TextBlock Caption(string text, string color = "Muted")
    {
        var caption = Ui.Text(text, 12, color);
        caption.Height = 18;
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        return caption;
    }

    private sealed class PointSlider : Slider
    {
        public PointSlider()
        {
            // An implicit style does not reach derived controls.
            SetResourceReference(StyleProperty, typeof(Slider));
            Orientation = Orientation.Vertical;
            Minimum = 1;
            Maximum = FanCurve.MaximumLevel;
            TickFrequency = SmallChange = LargeChange = 1;
            IsSnapToTickEnabled = IsMoveToPointEnabled = true;
            HorizontalAlignment = HorizontalAlignment.Center;
        }

        public string SpeedText => Locale.Format(S.FanPointSpeed, FanCurve.RpmOf((int)Math.Round(Value)));

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        protected override void OnValueChanged(double oldValue, double newValue)
        {
            base.OnValueChanged(oldValue, newValue);
            if (UIElementAutomationPeer.FromElement(this) is Peer peer) peer.AnnounceSpeed();
        }
    }

    // A screen reader would otherwise announce the level, which means nothing to the user.
    private sealed class Peer(PointSlider slider) : SliderAutomationPeer(slider), IValueProvider
    {
        private string _announced = "";

        public string Value => slider.SpeedText;
        public bool IsReadOnly => true;

        public void SetValue(string value) => throw new InvalidOperationException();

        public override object GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

        public void AnnounceSpeed()
        {
            var previous = _announced;
            _announced = Value;
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, previous, _announced);
        }
    }
}
