using System.Windows.Automation;
using System.Windows.Input;

namespace PowerModes.Tray;

internal sealed record ModeView(PowerMode Id, string PathData, SolidColorBrush Color)
{
    public string Name => Id switch
    {
        PowerMode.Idle => S.Idle,
        PowerMode.Light => S.Light,
        PowerMode.Medium => S.Medium,
        PowerMode.Game => S.Game,
        PowerMode.Max => S.Max,
        _ => throw new ArgumentOutOfRangeException()
    };
    public string Description => Id switch
    {
        PowerMode.Idle => S.IdleHint,
        PowerMode.Light => S.LightHint,
        PowerMode.Medium => S.MediumHint,
        PowerMode.Game => S.GameHint,
        PowerMode.Max => S.MaxHint,
        _ => throw new ArgumentOutOfRangeException()
    };
    public string Short => Id == PowerMode.Max ? S.MaxShort : Name;
    public string Number => ((int)Id + 1).ToString();
    public DrawingImage Symbol { get; } = Icons.Drawing(PathData, Color);
    public Image Icon(double size = 18) => Icons.Image(Symbol, size);

    public static readonly ModeView[] All =
    [
        new(PowerMode.Idle, Icons.Moon, Ui.Paint("#9aa0a6")),
        new(PowerMode.Light, Icons.Leaf, Ui.Paint("#3fb950")),
        new(PowerMode.Medium, Icons.Gauge, Ui.Paint("#d29922")),
        new(PowerMode.Game, Icons.Gamepad, Ui.Paint("#f85149")),
        new(PowerMode.Max, Icons.Bolt, Ui.Paint("#a371f7"))
    ];
    public static ModeView For(PowerMode mode) => All[(int)mode];
    public static string Limits(ModeSettings value)
    {
        var watts = value.SustainedWatts == value.PeakWatts ? $"{value.PeakWatts}" : $"{value.SustainedWatts}–{value.PeakWatts}";
        return Locale.Format(S.PowerLimits, value.TemperatureLimitC, watts, value.BoostEnabled ? S.WithBoost : S.WithoutBoost);
    }
}

internal static class Ui
{
    public static T Resource<T>(string key) => (T)Application.Current.FindResource(key);
    public static SolidColorBrush Brush(string key) => Resource<SolidColorBrush>(key);
    public static SolidColorBrush Paint(string hex)
    {
        var paint = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        paint.Freeze();
        return paint;
    }

    public static void Label(DependencyObject element, string value) => AutomationProperties.SetName(element, value);

    public static TextBlock Text(string value, double size = 14, string color = "Ink", bool bold = false) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = Brush(color),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    public static Button Action(object content, RoutedEventHandler handler, string? style = null)
    {
        var button = new Button { Content = content };
        if (style != null) button.Style = Resource<Style>(style);
        button.Click += handler;
        return button;
    }

    public static StackPanel Row(params FrameworkElement[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in controls) row.Children.Add(c);
        return row;
    }

    public static ComboBox Choose(PowerMode selected, double width = 172) => new()
    {
        Width = width,
        ItemTemplate = Resource<DataTemplate>("ModeChoice"),
        ItemsSource = ModeView.All,
        SelectedIndex = (int)selected
    };

    public static string Degrees(int? value) => value is null ? S.Unavailable : $"{value}°";
    public static string Watts(int? value) => value is null ? "—" : $"{value} {S.Watt}";
    public static string Frequency(int? value) => value is null ? "—" :
        (value.Value / 1000.0).ToString("F1", S.Culture) + " " + S.GHz;
    public static string FanSpeeds(Telemetry sensors) =>
        Locale.Format(S.FanSpeeds, (object?)sensors.Fan1Rpm ?? "—", (object?)sensors.Fan2Rpm ?? "—");
    public static string KeyName(Hotkey hotkey)
    {
        List<string> keys = [];
        if ((hotkey.Modifiers & 2) != 0) keys.Add("Ctrl");
        if ((hotkey.Modifiers & 1) != 0) keys.Add("Alt");
        if ((hotkey.Modifiers & 4) != 0) keys.Add("Shift");
        if ((hotkey.Modifiers & 8) != 0) keys.Add("Win");
        keys.Add(hotkey.Key switch
        {
            192 => S.Backtick,
            >= 48 and <= 57 => ((char)hotkey.Key).ToString(),
            _ => KeyInterop.KeyFromVirtualKey(hotkey.Key).ToString()
        });
        return string.Join(" + ", keys);
    }

    public static void Place(Window window, double above = 0)
    {
        window.UpdateLayout();
        var cursor = Forms.Cursor.Position;
        var area = Forms.Screen.FromPoint(cursor).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(window);
        window.Left = (area.Right / dpi.DpiScaleX) - window.ActualWidth - 4;
        window.Top = (area.Bottom / dpi.DpiScaleY) - window.ActualHeight - 4 - above;
    }
}
