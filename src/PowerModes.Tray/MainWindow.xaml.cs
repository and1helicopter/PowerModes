using System.Windows.Input;
using System.Windows.Controls.Primitives;

namespace PowerModes.Tray;

public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly Meter[] _meters = [new(), new(), new()];
    private readonly List<Button> _buttons = [];
    private readonly StackPanel _menu = new();
    private readonly Border _panel;
    private readonly UIElement _flyout;
    private bool _isMenu;
    public bool IsFlyout => IsVisible && !_isMenu;

    public MainWindow()
    {
        InitializeComponent();
        _app = (App)Application.Current;
        _panel = (Border)Content;
        _flyout = _panel.Child;
        foreach (var meter in _meters) Meters.Children.Add(meter);
        foreach (var mode in ModeView.All)
        {
            var stack = new StackPanel();
            stack.Children.Add(Ui.Dot(mode.Color, 14));
            var name = Ui.Text(mode.Short, 12);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new(0, 6, 0, 0);
            stack.Children.Add(name);
            var tile = Ui.Action(stack, async (_, _) => await _app.Send(new("setMode", mode.Id)));
            Ui.Label(tile, mode.Name);
            tile.Margin = new(3, 0, 3, 0);
            tile.Padding = new(0, 10, 0, 10);
            tile.FontSize = 12;
            ToolTipService.SetShowOnDisabled(tile, true);
            _buttons.Add(tile);
            Tiles.Children.Add(tile);

            var row = new Grid();
            var mark = Ui.Glyph("\uE73E", 14);
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(mark);
            var label = Ui.Text(mode.Name);
            label.Margin = new(24, 0, 0, 0);
            var dot = Ui.Dot(mode.Color);
            dot.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(dot);
            row.Children.Add(label);
            var item = MenuItem(row, async (_, _) =>
            {
                Hide();
                await _app.Send(new("setMode", mode.Id));
            });
            Ui.Label(item, mode.Name);
        }
        _menu.Children.Add(new Border { Height = 1, Background = Ui.Brush("Line"), Margin = new(8, 6, 8, 6) });
        AddCommand("\uE713", "Настройки", OpenSettings);
        AddCommand("\uE7E8", "Выход", (_, _) => _app.ExitTray());
        Deactivated += (_, _) => Hide();
        Closing += (_, e) =>
        {
            // The same popup is reused on every click, including after Alt+F4.
            if (_app.Exiting) return;
            e.Cancel = true;
            Hide();
        };
        PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) Hide(); };
        SizeChanged += (_, _) => { if (IsVisible) Ui.Place(this); };
    }

    private Button MenuItem(object content, RoutedEventHandler action)
    {
        var button = Ui.Action(content, action, "Plain");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new(11, 7, 11, 7);
        _menu.Children.Add(button);
        return button;
    }

    private void AddCommand(string glyph, string name, RoutedEventHandler action)
    {
        var icon = Ui.Glyph(glyph, 15);
        icon.Margin = new(0, 0, 10, 0);
        Ui.Label(MenuItem(Ui.Row(icon, Ui.Text(name)), action), name);
    }

    public void Open(bool menu)
    {
        if (IsVisible && _isMenu == menu) { Hide(); return; }
        Prepare(menu);
        Show();
        Ui.Place(this);
        Activate();
        _ = _app.Send(new("status"));
    }

    internal void Prepare(bool menu)
    {
        _isMenu = menu;
        _panel.Child = menu ? _menu : _flyout;
        _panel.Padding = menu ? new(5) : new(15, 13, 15, 15);
        Width = menu ? 288 : 420;
        Refresh();
    }

    public void Refresh()
    {
        var state = _app.State;
        var mode = ModeView.For(state.Decision.EffectiveMode);
        var s = state.Sensors ?? new();
        Heading.Text = _app.Online ? $"Режим: {mode.Name}" : "PowerModes";
        Reason.Text = _app.Online ? state.Decision.Reason : "Нет связи со службой";
        Reason.ToolTip = Reason.Text;
        TestLabel.Visibility = state.Simulated ? Visibility.Visible : Visibility.Collapsed;
        var cap = state.Config.Modes[mode.Id].TemperatureLimitC;
        _meters[0].Update($"Процессор · ≤{cap}°", s.CpuTemperatureC, false, cap);
        _meters[1].Update("NVIDIA GPU", s.GpuTemperatureC, s.NvidiaActive == false);
        _meters[2].Update("Видеопамять", s.VramTemperatureC, s.NvidiaActive == false);
        CpuPower.Text = Ui.Watts(s.CpuWatts);
        CpuClock.Text = Ui.Frequency(s.CpuMhz);
        GpuPower.Text = Ui.Watts(s.GpuWatts);
        PowerSource.Text = state.OnBattery ? "Батарея" : "От сети";
        foreach (var view in ModeView.All)
        {
            var i = (int)view.Id;
            var active = _app.Online && mode == view;
            var enabled = _app.Online && ModeEngine.CanSelect(view.Id, state.OnBattery, state.Config.Modes);
            var button = _buttons[i];
            var item = (Button)_menu.Children[i];
            ((Grid)item.Content).Children[0].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            button.IsEnabled = item.IsEnabled = enabled;
            item.Background = active ? Ui.Brush("Raised") : Brushes.Transparent;
            button.BorderBrush = active ? view.Color : Brushes.Transparent;
            var color = view.Color.Color;
            button.Background = active ? new SolidColorBrush(Color.FromArgb(56, color.R, color.G, color.B)) : Ui.Brush("Raised");
            button.ToolTip = !enabled && _app.Online ? "Недоступен от батареи" : ModeView.Limits(state.Config.Modes[view.Id]);
        }
        Notice.Text = _app.Message ?? (state.OnBattery ? "От батареи «Максимальный» недоступен." : "");
        Notice.Visibility = string.IsNullOrEmpty(Notice.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenSettings(object sender, RoutedEventArgs args)
    {
        Hide();
        _app.OpenSettings();
    }

    private sealed class Meter : Border
    {
        private readonly TextBlock _value = Ui.Text("—", 23, bold: true);
        private readonly TextBlock _label = Ui.Text("", 12, "Muted");
        private readonly Border _bar = new() { Height = 4, CornerRadius = new(2), Background = Ui.Brush("Edge") };
        private readonly Border _fill = new() { CornerRadius = new(2), HorizontalAlignment = HorizontalAlignment.Left };
        public Meter()
        {
            Background = Ui.Brush("Raised");
            CornerRadius = new(6);
            Margin = new(3, 0, 3, 0);
            Padding = new(10, 9, 10, 10);
            _value.Height = 30;
            _bar.Margin = new(0, 8, 0, 0);
            _bar.Child = _fill;
            Child = new StackPanel { Children = { _value, _label, _bar } };
        }

        public void Update(string name, int? temperature, bool asleep, int cap = 95)
        {
            _value.Text = asleep ? "спит" : Ui.Degrees(temperature);
            _value.FontSize = temperature.HasValue ? 23 : 16;
            _value.Foreground = Ui.Brush(temperature.HasValue ? "Ink" : "Muted");
            _label.Text = name;
            _bar.Visibility = temperature.HasValue ? Visibility.Visible : Visibility.Hidden;
            _fill.Background = temperature >= cap ? Ui.Brush("Danger") : temperature >= 70 ? Ui.Brush("Accent") : Ui.Brush("Good");
            _fill.Width = Math.Clamp(temperature ?? 0, 0, 100) * .98;
        }
    }
}
