using System.Windows.Automation;
using System.Windows.Input;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly List<Button> _nav = [];
    private readonly List<TextBlock> _numbers = [];
    private int _index = -1;
    private Button? _useMode;
    private bool _dirty;
    private int? _pending;
    private bool _closePending;
    private bool _busy;
    private bool _online;
    private bool _capturing;
    private readonly Dictionary<AppRule, TextBlock> _indicators = new();
    private AppRule[] _shownRules = [];
    private readonly string[] _groups = ["Приложения", "Горячие клавиши", "Поведение"];

    public SettingsWindow(App app)
    {
        InitializeComponent();
        _app = app;
        _online = app.Online;
        foreach (var caption in new[] { "CPU", "NVIDIA GPU", "Видеопамять", "Мощность CPU", "Частота CPU", "Мощность GPU" })
        {
            var number = Ui.Text("", 15, bold: true);
            number.FontFamily = Ui.Resource<FontFamily>("Numbers");
            _numbers.Add(number);
            Readings.Children.Add(new StackPanel
            {
                Margin = new(0, 0, 20, 0),
                Children = { Ui.Text(caption, 12, "Muted"), number }
            });
        }
        Group("Режимы");
        foreach (var mode in ModeView.All) Nav(mode.Name, Ui.Dot(mode.Color, 11));
        Group("Общие");
        string[] glyphs = ["\uE71D", "\uE765", "\uE713"];
        for (int i = 0; i < _groups.Length; i++) Nav(_groups[i], Ui.Glyph(glyphs[i], 16));
        Navigate((int)_app.State.Decision.EffectiveMode);
        PreviewKeyDown += OnKey;
        Closing += (_, e) =>
        {
            if (_app.Exiting) return;
            if (_busy) { e.Cancel = true; return; }
            if (_dirty && !_closePending)
            {
                e.Cancel = true;
                AskToDiscard(null);
            }
        };
        Closed += (_, _) => _app.SetCapture(false);
        SizeChanged += (_, _) => Supply.Visibility = ActualHeight < 546 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Group(string title)
    {
        var heading = Ui.Text(title, 12, "Muted", true);
        heading.Margin = new(12, 18, 0, 7);
        Navigation.Children.Add(heading);
    }

    private void Nav(string name, FrameworkElement icon)
    {
        var index = _nav.Count;
        var slot = new Border { Width = 18, Child = icon, Margin = new(0, 0, 9, 0) };
        var row = Ui.Row(slot, new TextBlock { Text = name });
        var button = Ui.Action(row, (_, _) =>
        {
            if (_index == index || _busy) return;
            if (_dirty) AskToDiscard(index);
            else Navigate(index);
        }, "Plain");
        Ui.Label(button, name);
        button.Padding = new(12, 9, 5, 9);
        button.BorderThickness = new(0);
        button.Margin = new(0, 1, 0, 1);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        var line = new Border { Width = 3, CornerRadius = new(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 7, 0, 7), IsHitTestVisible = false };
        Navigation.Children.Add(new Grid { Children = { button, line } });
        _nav.Add(button);
    }

    private void AskToDiscard(int? target)
    {
        _pending = target;
        Feedback.Text = "Есть несохранённые изменения.";
        Feedback.Foreground = Ui.Brush("Accent");
        if (Actions.Children.OfType<Button>().Any(b => b.Tag is "discard")) return;
        var drop = Ui.Action("Не сохранять", (_, _) =>
        {
            _dirty = false;
            if (_pending is { } index) Navigate(index);
            else { _closePending = true; Close(); }
        }, "Plain");
        drop.Tag = "discard";
        Actions.Children.Insert(0, drop);
    }

    internal void Navigate(int index)
    {
        EndCapture();
        _index = index;
        _dirty = false;
        _pending = null;
        _useMode = null;
        _indicators.Clear();
        Scroller.ScrollToTop();
        Feedback.Text = "";
        Actions.Children.Clear();
        Page.Children.Clear();
        for (var i = 0; i < _nav.Count; i++)
        {
            var nav = _nav[i];
            nav.Background = i == index ? Ui.Brush("Tint") : Brushes.Transparent;
            nav.Foreground = Ui.Brush(i == index ? "Accent" : "Ink");
            ((Border)((Grid)nav.Parent).Children[1]).Background = i == index ? Ui.Brush("Accent") : null;
        }
        if (index < 5) ModePage(ModeView.All[index]);
        else if (index == 5) AppsPage();
        else if (index == 6) HotkeysPage();
        else BehaviorPage();
        Refresh();
    }

    public void Refresh()
    {
        var state = _app.State;
        if (_online != _app.Online)
        {
            _online = _app.Online;
            if (!_dirty && !_busy && _online && _index >= 0)
            {
                Navigate(_index);
                return;
            }
        }
        Actions.IsEnabled = !_busy;
        foreach (var button in Actions.Children.OfType<Button>())
            button.IsEnabled = _online || button.Tag is "discard";
        var mode = ModeView.For(state.Decision.EffectiveMode);
        var s = state.Sensors ?? new();
        Badge.Visibility = !state.Simulated && _app.Online ? Visibility.Collapsed : Visibility.Visible;
        BadgeText.Text = _app.Online ? "Симуляция" : "Нет связи";
        _numbers[0].Text = $"{Ui.Degrees(s.CpuTemperatureC)} / {state.Config.Modes[mode.Id].TemperatureLimitC}°";
        _numbers[1].Text = s.NvidiaActive == false ? "спит" : Ui.Degrees(s.GpuTemperatureC);
        _numbers[2].Text = s.NvidiaActive == false ? "спит" : Ui.Degrees(s.VramTemperatureC);
        _numbers[3].Text = Ui.Watts(s.CpuWatts);
        _numbers[4].Text = Ui.Frequency(s.CpuMhz);
        _numbers[5].Text = Ui.Watts(s.GpuWatts);
        ModeDot.Fill = _app.Online ? mode.Color : Ui.Brush("Edge");
        ActiveMode.Text = _app.Online ? mode.Name : "Нет связи";
        Reason.Text = _app.Online ? state.Decision.Reason : "Ожидание службы";
        Reason.ToolTip = Reason.Text;
        PowerIcon.Text = state.OnBattery ? "\uE83F" : "\uE945";
        SourceName.Text = state.OnBattery ? "От батареи" : "Питание от сети";
        AlertText.Text = _app.Message;
        Alert.Visibility = string.IsNullOrEmpty(AlertText.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (_useMode != null)
        {
            var can = ModeEngine.CanSelect((PowerMode)_index, state.OnBattery, state.Config.Modes);
            var active = (int)mode.Id == _index;
            _useMode.IsEnabled = !active && can && _app.Online && !_dirty;
            _useMode.Content = active ? "Активен" : !can ? "Только от сети" : "Включить";
            _useMode.ToolTip = _dirty ? "Сначала сохраните изменения" : null;
        }
        if (_index == 5 && !_busy && !_dirty && !_shownRules.SequenceEqual(state.Config.Rules))
        {
            Navigate(5);
            return;
        }
        foreach (var (rule, indicator) in _indicators)
        {
            var running = state.Running.Contains(rule.ExecutablePath ?? rule.Name, StringComparer.OrdinalIgnoreCase);
            indicator.Text = running ? "●  запущено" : rule.ExecutablePath == null ? "Ждёт запуска" : Path.GetFileName(rule.ExecutablePath);
            indicator.Foreground = Ui.Brush(running ? "Good" : "Muted");
        }
    }

    private void Head(string title, string description, FrameworkElement? extra = null, Brush? dot = null)
    {
        var row = new DockPanel();
        if (extra != null) { DockPanel.SetDock(extra, Dock.Right); row.Children.Add(extra); }
        if (dot != null)
        {
            var mark = Ui.Dot(dot, 13);
            mark.Margin = new(0, 1, 11, 0);
            row.Children.Add(mark);
        }
        row.Children.Add(Ui.Text(title, 21, bold: true));
        Page.Children.Add(row);
        var sub = Ui.Text(description, 13, "Muted");
        sub.Margin = new(0, 4, 0, 14);
        sub.TextWrapping = TextWrapping.Wrap;
        Page.Children.Add(sub);
    }

    private void Field(string name, string hint, FrameworkElement input)
    {
        var panel = new DockPanel();
        DockPanel.SetDock(input, Dock.Right);
        input.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(input);
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        label.Children.Add(Ui.Text(name));
        if (hint.Length > 0) label.Children.Add(Ui.Text(hint, 12, "Muted"));
        panel.Children.Add(label);
        Page.Children.Add(new Border
        {
            MinHeight = 55,
            BorderThickness = new(0, 0, 0, 1),
            BorderBrush = Ui.Brush("Line"),
            Child = panel
        });
    }

    private Button Footer(string name, RoutedEventHandler handler, bool primary = false)
    {
        var button = Ui.Action(name, handler, primary ? "Primary" : null);
        button.Margin = new(8, 0, 0, 0);
        Ui.Label(button, name);
        Actions.Children.Add(button);
        if (primary) button.IsDefault = true;
        return button;
    }

    private void Notice(string text, string color = "Muted")
    {
        Feedback.Foreground = Ui.Brush(color);
        Feedback.Text = text;
        Feedback.ToolTip = text;
    }

    private void Changed()
    {
        _dirty = true;
        if (_useMode != null) _useMode.IsEnabled = false;
        Notice("Есть изменения", "Accent");
    }

    private async Task<bool> Save(Request request, string message = "Сохранено", bool reload = true)
    {
        if (_busy) return false;
        _busy = true;
        Page.IsEnabled = Actions.IsEnabled = false;
        Notice("Сохранение…");
        var ok = await _app.Send(request);
        Page.IsEnabled = Actions.IsEnabled = true;
        _busy = false;
        if (ok)
        {
            _dirty = false;
            if (reload) Navigate(_pending ?? _index);
            Notice(message, "Good");
        }
        else Notice("Не удалось сохранить", "Danger");
        return ok;
    }

    private void Minimize(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void CloseSettings(object sender, RoutedEventArgs args) => Close();
}
