using System.Globalization;
using System.Windows.Automation;
using System.Windows.Input;

namespace PowerModes.Tray;

internal sealed record ModeView(PowerMode Id, string Name, string Description, SolidColorBrush Color)
{
    public string Short => Id == PowerMode.Max ? "Макс" : Name;
    public string Number => ((int)Id + 1).ToString();
    public static readonly ModeView[] All =
    [
        new(PowerMode.Idle, "Простой", "Чтение и работа без нагрузки. Целевая температура 40–45 °C.", Ui.Paint("#9aa0a6")),
        new(PowerMode.Light, "Лёгкий", "Браузер, видео и мессенджеры.", Ui.Paint("#3fb950")),
        new(PowerMode.Medium, "Средний", "Игры на встроенной графике, сборка проектов и работа с архивами.", Ui.Paint("#d29922")),
        new(PowerMode.Game, "Игровой", "Игры на NVIDIA с ограничением мощности процессора.", Ui.Paint("#f85149")),
        new(PowerMode.Max, "Максимальный", "Требовательные игры на NVIDIA. Доступен только при питании от сети.", Ui.Paint("#a371f7"))
    ];
    public static ModeView For(PowerMode mode) => All[(int)mode];
    public static string Limits(ModeSettings value)
    {
        var watts = value.SustainedWatts == value.PeakWatts ? $"{value.PeakWatts}" : $"{value.SustainedWatts}–{value.PeakWatts}";
        return $"до {value.TemperatureLimitC} °C  ·  {watts} Вт  ·  {(value.BoostEnabled ? "с бустом" : "без буста")}";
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
    public static Shape.Ellipse Dot(Brush color, double size = 10) => new()
    {
        Fill = color,
        Width = size,
        Height = size,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static TextBlock Text(string value, double size = 14, string color = "Ink", bool bold = false) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = Brush(color),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    public static TextBlock Glyph(string symbol, double size = 16) => new()
    {
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = size,
        Text = symbol,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center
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

    public static string Degrees(int? value) => value is null ? "н/д" : $"{value}°";
    public static string Watts(int? value) => value is null ? "—" : $"{value} Вт";
    public static string Frequency(int? value) => value is null ? "—" :
        (value.Value / 1000.0).ToString("F1", CultureInfo.GetCultureInfo("ru-RU")) + " ГГц";
    public static string KeyName(Hotkey hotkey)
    {
        List<string> keys = [];
        if ((hotkey.Modifiers & 2) != 0) keys.Add("Ctrl");
        if ((hotkey.Modifiers & 1) != 0) keys.Add("Alt");
        if ((hotkey.Modifiers & 4) != 0) keys.Add("Shift");
        if ((hotkey.Modifiers & 8) != 0) keys.Add("Win");
        keys.Add(hotkey.Key switch
        {
            192 => "Ё",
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
