using System.Windows.Automation;
using System.Windows.Input;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly List<Button> _nav = [];
    private readonly List<TextBlock> _numbers = [];
    private TextBlock _memoryCaption = null!;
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
    private readonly DrawingImage _battery = Icons.Drawing(Icons.Battery, Ui.Brush("Muted"));
    private readonly DrawingImage _plug = Icons.Drawing(Icons.Plug, Ui.Brush("Muted"));

    public SettingsWindow(App app)
    {
        InitializeComponent();
        VersionLabel.Text = App.DisplayVersion;
        _app = app;
        _online = app.Online;
        BuildChrome();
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
        Closed += (_, _) =>
        {
            StopUsage();
            _app.SetCapture(false);
        };
        StateChanged += (_, _) => FollowWindowState();
        _usageTimer.Tick += (_, _) => _ = LoadUsage();
        SizeChanged += (_, _) => Supply.Visibility = ActualHeight < 546 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ChangeLanguage(object sender, RoutedEventArgs args)
    {
        if (_busy || sender is not Button { Tag: string code } || (code == "en") == Locale.English) return;
        if (!_app.ChangeLanguage(code)) { Notice(S.LanguageError, "Danger"); return; }
        var offset = Scroller.VerticalOffset;
        BuildChrome();
        Navigate(_index, keepChanges: true);
        Scroller.ScrollToVerticalOffset(offset);
    }

    private void BuildChrome()
    {
        Title = $"PowerModes — {S.Settings}";
        SettingsTitle.Text = S.Settings;
        MinimizeButton.ToolTip = S.Minimize;
        CloseButton.ToolTip = S.HideTray;
        Ui.Label(MinimizeButton, S.Minimize);
        Ui.Label(CloseButton, S.HideTray);
        LanguageIcon.Source = Icons.Drawing(Icons.Globe, Ui.Brush("Muted"));
        Languages.ToolTip = S.ChooseLanguage;
        Ui.Label(Languages, S.ChooseLanguage);
        foreach (var button in new[] { Russian, English })
        {
            var selected = (button == English) == Locale.English;
            button.Background = selected ? Ui.Brush("Accent") : Brushes.Transparent;
            button.Foreground = Ui.Brush(selected ? "AccentInk" : "Muted");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _nav.Clear();
        _numbers.Clear();
        Readings.Children.Clear();
        Navigation.Children.Clear();
        foreach (var caption in new[] { "CPU", "RTX 4060", S.VideoMemory, S.CpuPower, S.CpuClock, S.GpuPower })
        {
            var number = Ui.Text("", 15, bold: true);
            number.FontFamily = Ui.Resource<FontFamily>("Numbers");
            var label = Ui.Text(caption, 12, "Muted");
            if (_numbers.Count == 2) _memoryCaption = label;
            _numbers.Add(number);
            Readings.Children.Add(new StackPanel
            {
                Margin = new(0, 0, 20, 0),
                Children = { label, number }
            });
        }
        Group(S.Modes);
        foreach (var mode in ModeView.All) Nav(mode.Name, mode.Icon());
        Group(S.General);
        Nav(S.Apps, Icons.Icon(Icons.Grid));
        Nav(S.Hotkeys, Icons.Icon(Icons.Keyboard));
        Nav(S.Behavior, Icons.Icon(Icons.Sliders));
        Nav(S.Statistics, Icons.Icon(Icons.LineChart));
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
        Notice(S.Unsaved, "Accent");
        if (Actions.Children.OfType<Button>().Any(b => b.Tag is "discard")) return;
        var drop = Ui.Action(S.Discard, (_, _) =>
        {
            _dirty = false;
            if (_pending is { } index) Navigate(index);
            else { _closePending = true; Close(); }
        }, "Plain");
        drop.Tag = "discard";
        Actions.Children.Insert(0, drop);
    }

    internal void Navigate(int index, bool keepChanges = false)
    {
        EndCapture();
        StopUsage();
        var restore = keepChanges && _dirty && _index == index;
        var discard = restore && Actions.Children.OfType<Button>().Any(b => b.Tag is "discard");
        var pending = _pending;
        var modeDraft = restore ? _readMode?.Invoke() : null;
        var behaviorDraft = restore ? _readBehavior?.Invoke() : null;
        _readMode = null;
        _readBehavior = null;
        _keyButton = null;
        _index = index;
        _dirty = false;
        _pending = null;
        _useMode = null;
        _indicators.Clear();
        Scroller.ScrollToTop();
        Notice("");
        Actions.Children.Clear();
        Page.Children.Clear();
        for (var i = 0; i < _nav.Count; i++)
        {
            var nav = _nav[i];
            nav.Background = i == index ? Ui.Brush("Tint") : Brushes.Transparent;
            nav.Foreground = Ui.Brush(i == index ? "Accent" : "Ink");
            ((Border)((Grid)nav.Parent).Children[1]).Background = i == index ? Ui.Brush("Accent") : null;
        }
        if (index < 5) ModePage(ModeView.All[index], modeDraft);
        else if (index == 5) AppsPage();
        else if (index == 6) HotkeysPage(restore);
        else if (index == 7) BehaviorPage(behaviorDraft);
        else StatisticsPage();
        if (restore) Changed();
        if (discard) AskToDiscard(pending);
        Refresh();
    }

    public void Refresh()
    {
        var state = _app.State;
        if (_online != _app.Online)
        {
            _online = _app.Online;
            // Statistics do not depend on the service, so a rebuild would only lose the focus and the cursor.
            if (!_dirty && !_busy && _online && _index is >= 0 and not StatisticsIndex)
            {
                Navigate(_index);
                return;
            }
        }
        Actions.IsEnabled = Languages.IsEnabled = !_busy;
        foreach (var button in Actions.Children.OfType<Button>())
            button.IsEnabled = _online || button.Tag is "discard";
        var mode = ModeView.For(state.Decision.EffectiveMode);
        var s = state.Sensors ?? new();
        Badge.Visibility = !state.Simulated && _app.Online ? Visibility.Collapsed : Visibility.Visible;
        Badge.ToolTip = _app.Online ? S.SimulationInfo : S.ServiceOffline;
        BadgeText.Text = _app.Online ? S.Simulation : S.Offline;
        _numbers[0].Text = $"{Ui.Degrees(s.CpuTemperatureC)} / {state.Config.Modes[mode.Id].TemperatureLimitC}°";
        _numbers[1].Text = _app.Graphics.NvidiaLabel(s) ?? RtxTemperature(state, s);
        Radeon.Text = _app.Graphics.RadeonText;
        Fans.Text = Ui.FanSpeeds(s);
        _memoryCaption.Text = _app.Graphics.MemoryLabel(s);
        _numbers[2].Text = _app.Graphics.MemoryText;
        _numbers[2].ToolTip = _app.Graphics.MemoryHint;
        _numbers[3].Text = Ui.Watts(s.CpuWatts);
        _numbers[4].Text = Ui.Frequency(s.CpuMhz);
        _numbers[5].Text = Ui.Watts(s.GpuWatts);
        ModeSymbol.Source = _app.Online ? mode.Symbol : null;
        ActiveMode.Text = _app.Online ? mode.Name : S.Offline;
        Reason.Text = _app.Online ? Locale.ServiceText(state.Decision.Reason) : S.Waiting;
        Reason.ToolTip = Reason.Text;
        PowerIcon.Source = state.OnBattery ? _battery : _plug;
        SourceName.Text = state.OnBattery ? S.BatteryPower : S.AcPower;
        AlertText.Text = _app.Message;
        var isInformation = _app.Message == S.FanYielded;
        Alert.Background = Ui.Brush(isInformation ? "Tint" : "DangerTint");
        AlertText.Foreground = Ui.Brush(isInformation ? "Accent" : "Danger");
        Alert.Visibility = string.IsNullOrEmpty(AlertText.Text) ? Visibility.Collapsed : Visibility.Visible;
        if (_useMode != null)
        {
            var can = ModeEngine.CanSelect((PowerMode)_index, state.OnBattery, state.Config.Modes);
            // After Fn+Q the active mode can be selected again to return to its fan settings.
            var active = (int)mode.Id == _index && !HasYieldedFans(state);
            _useMode.IsEnabled = !active && can && _app.Online && !_dirty;
            _useMode.Content = active ? S.Active : !can ? S.OnlyAC : S.Activate;
            _useMode.ToolTip = _dirty ? S.SaveFirst : null;
        }
        if (_index == 5 && !_busy && !_dirty && !_shownRules.SequenceEqual(state.Config.Rules))
        {
            Navigate(5);
            return;
        }
        foreach (var (rule, indicator) in _indicators)
        {
            var running = state.Running.Contains(rule.ExecutablePath ?? rule.Name, StringComparer.OrdinalIgnoreCase);
            indicator.Text = running ? S.Running : rule.ExecutablePath == null ? S.Pending : Path.GetFileName(rule.ExecutablePath);
            indicator.Foreground = Ui.Brush(running ? "Good" : "Muted");
        }
    }

    private static bool HasYieldedFans(Status state) => state.Warning == Locale.Neutral(nameof(S.FanYielded));

    // The limit is shown only while it can be active.
    private static string RtxTemperature(Status state, Telemetry sensors)
    {
        var temperature = Ui.Degrees(sensors.GpuTemperatureC);
        var limit = state.Config.Modes[state.Decision.EffectiveMode].GpuTemperatureLimitC;
        return limit == 0 || state.OnBattery || HasYieldedFans(state) ? temperature : $"{temperature} / {limit}°";
    }

    private void Head(string title, string description, FrameworkElement? extra = null, ModeView? mode = null)
    {
        var row = new DockPanel();
        if (extra != null) { DockPanel.SetDock(extra, Dock.Right); row.Children.Add(extra); }
        if (mode != null)
        {
            var mark = mode.Icon(24);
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
        AddSection(panel);
    }

    private Border AddSection(UIElement content)
    {
        var section = new Border
        {
            MinHeight = 55,
            BorderThickness = new(0, 0, 0, 1),
            BorderBrush = Ui.Brush("Line"),
            Child = content
        };
        Page.Children.Add(section);
        return section;
    }

    private Button Footer(string name, string icon, RoutedEventHandler handler, bool primary = false)
    {
        var button = Ui.Action(Icons.Caption(icon, name, primary), handler, primary ? "Primary" : null);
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
        Notice(S.Changes, "Accent");
    }

    private async Task<bool> Save(Request request, string? message = null, bool reload = true)
    {
        if (_busy) return false;
        _busy = true;
        Page.IsEnabled = Actions.IsEnabled = Languages.IsEnabled = false;
        Notice(S.Saving);
        var ok = await _app.Send(request);
        Page.IsEnabled = Actions.IsEnabled = Languages.IsEnabled = true;
        _busy = false;
        if (ok)
        {
            _dirty = false;
            if (reload) Navigate(_pending ?? _index);
            Notice(message ?? S.Saved, "Good");
        }
        else Notice(S.SaveFailed, "Danger");
        return ok;
    }

    private void Minimize(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void CloseSettings(object sender, RoutedEventArgs args) => Close();
}
