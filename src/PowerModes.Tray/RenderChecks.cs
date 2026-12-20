#if DEBUG
using System.Windows.Media.Imaging;

namespace PowerModes.Tray;

public partial class App
{
    // Offline rendering uses the same controls as the running app. No pipe, keys, sensors or registry.
    private void RenderChecks(string folder)
    {
        Directory.CreateDirectory(folder);
        _languageFile = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            Online = true;
            _registered = new();
            Locale.Apply("ru");
            var initial = State;
            var settings = new SettingsWindow(this);
            _flyout = new MainWindow();
            var menu = _flyout;
            var output = folder;
            void Capture(Window window, string name)
            {
                var root = (FrameworkElement)window.Content;
                root.UpdateLayout(); // lets a notice that has just appeared reach the measured height
                var height = window.SizeToContent == SizeToContent.Height ? double.PositiveInfinity : window.Height;
                root.Measure(new Size(window.Width, height));
                var size = new Size(window.Width, double.IsInfinity(height) ? root.DesiredSize.Height : height);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(output, name + ".png"));
                png.Save(file);
            }

            void CaptureLanguage()
            {
                Graphics = GpuReadings.Preview(false);
                Directory.CreateDirectory(output);
                State = initial with
                {
                    Decision = new(PowerMode.Idle, PowerMode.Idle, "Выбран вручную"),
                    Sensors = new(44, 9, 2100, false, null, null, 0, 1400, 1400)
                };
                settings.Width = 896;
                settings.Height = 618;
                settings.Navigate(0);
                menu.Prepare(false);
                Capture(menu, "idle");
                Capture(settings, "settings");
                Graphics = GpuReadings.Preview(true);
                State = State with
                {
                    Decision = new(PowerMode.Light, PowerMode.Game, "из-за Cyberpunk2077.exe"),
                    Running = ["Cyberpunk 2077"],
                    Sensors = new(74, 48, 3800, true, 68, 72, 95, 4400, 4300)
                };
                menu.Refresh();
                Capture(menu, "game");
                State = State with { Sensors = State.Sensors with { VramTemperatureC = null } };
                menu.Refresh();
                Capture(menu, "memory");
                Capture(new ToastWindow(State, 0), "toast");
                settings.Navigate(5);
                Capture(settings, "profiles");
                settings.Navigate(6);
                Capture(settings, "keys");
                settings.Navigate(7);
                Capture(settings, "behavior");
                State = State with { OnBattery = true, Decision = new(PowerMode.Game, PowerMode.Game, "Ограничение от батареи") };
                menu.Refresh();
                Capture(menu, "battery");
                menu.Prepare(true);
                Capture(menu, "menu");
                var modes = new Dictionary<PowerMode, ModeSettings>(State.Config.Modes);
                modes[PowerMode.Medium] = modes[PowerMode.Medium] with { SustainedWatts = 30 };
                State = State with { Config = State.Config with { Modes = modes } };
                settings.Navigate(2);
                Capture(settings, "edited");
                settings.Width = 820;
                settings.Height = 506;
                settings.Navigate(4);
                Capture(settings, "small");
                CaptureCooling();
                CaptureStatistics();
            }

            void CaptureCooling()
            {
                var modes = new Dictionary<PowerMode, ModeSettings>(initial.Config.Modes);
                modes[PowerMode.Game] = modes[PowerMode.Game] with
                {
                    Fan = FanMode.Custom,
                    FanCurve = [1, 2, 3, 4, 5, 6, 8, 9, 10, 10],
                    GpuTemperatureLimitC = 75
                };
                State = initial with
                {
                    Config = initial.Config with { Modes = modes },
                    Decision = new(PowerMode.Game, PowerMode.Game, "Выбран вручную"),
                    Sensors = new(74, 48, 3800, true, 68, 72, 95, 4400, 4300)
                };
                settings.Navigate(3);
                CaptureBottom("curve-small");
                settings.Width = 896;
                settings.Height = 618;
                CaptureBottom("curve");
                settings.Navigate(0);
                CaptureBottom("idle-fans");
                State = State with { Warning = Locale.Neutral(nameof(S.FanYielded)) };
                settings.Navigate(3);
                Capture(settings, "yielded");
                menu.Prepare(false);
                Capture(menu, "yielded-panel");
                State = initial;
            }

            void CaptureStatistics()
            {
                var end = new DateTimeOffset(2026, 12, 19, 18, 30, 0, TimeSpan.Zero).ToUnixTimeSeconds();
                var hour = SampleUsage.Summarize(UsagePeriod.Hour, end);
                settings.ShowStatistics(hour);
                Capture(settings, "statistics");
                settings.ShowStatistics(SampleUsage.Summarize(UsagePeriod.Week, end));
                Capture(settings, "statistics-week");
                settings.ShowStatistics(new UsageSummaryBuilder(UsagePeriod.Hour, end).Build());
                Capture(settings, "statistics-empty");
                _preview = false; // the note about the approval belongs to the installed app
                settings.ShowStatistics(hour);
                Capture(settings, "statistics-nvidia");
                _preview = true;
                settings.Width = 820;
                settings.Height = 506;
                settings.ShowStatistics(hour);
                Capture(settings, "statistics-small");
            }

            void CaptureBottom(string name)
            {
                // The page has no scroll range before its first layout.
                Capture(settings, name);
                settings.ScrollToBottom();
                Capture(settings, name);
            }

            CaptureLanguage();
            settings.CheckLanguageSwitch();
            if (!Locale.English || Locale.Read(_languageFile) != "en") throw new InvalidOperationException("Language was not saved.");
            output = Path.Combine(folder, "en");
            CaptureLanguage();
            Shutdown();
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(folder, "error.log"), ex.ToString());
            Shutdown(1);
        }
        finally { File.Delete(_languageFile); }
    }
}

public sealed partial class SettingsWindow
{
    internal void ShowStatistics(UsageSummary summary)
    {
        _usagePeriod = summary.Period;
        Navigate(StatisticsIndex);
        ShowUsage(new(summary));
    }

    internal void ScrollToBottom()
    {
        Scroller.ScrollToBottom();
        Scroller.UpdateLayout();
    }

    internal void CheckLanguageSwitch()
    {
        static IEnumerable<T> Find<T>(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (child is T match) yield return match;
                foreach (var nested in Find<T>(child)) yield return nested;
            }
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Navigate(2);
        Find<TextBox>(Page).First().Text = "";
        Click(_nav[5]);
        Click(English);
        if (Title != "PowerModes — Settings" || !_dirty || _pending != 5 || _readMode!().Temperature != "" || Feedback.Text != S.Unsaved)
            throw new InvalidOperationException("Mode draft or discard prompt lost.");
        Click(Actions.Children.OfType<Button>().Single(button => button.Tag is "discard"));
        Find<TextBox>(Page).Single().Text = "Cyberpunk";
        Click(Russian);
        if (_index != 5 || Find<TextBox>(Page).Single().Text != "Cyberpunk")
            throw new InvalidOperationException("Profile filter lost.");
        _filter = "";
        Navigate(6);
        _newKey = new(2, 0x72);
        Changed();
        Click(English);
        if (!_dirty || !Equals(_keyButton!.Content, "Ctrl + F3")) throw new InvalidOperationException("Shortcut lost.");
        Navigate(7);
        Find<ComboBox>(Page).Single().SelectedIndex = 3;
        Click(Russian);
        if (!_dirty || _readBehavior!().ModeAfterBoot != PowerMode.Game) throw new InvalidOperationException("Boot mode lost.");
        Click(English);
        CheckStatisticsPeriod(Click);
        CheckCoolingDraft(Click);
    }

    private void CheckStatisticsPeriod(Action<Button> click)
    {
        Navigate(StatisticsIndex);
        var selector = ((DockPanel)Page.Children[0]).Children.OfType<PeriodSelector>().Single();
        ((StackPanel)selector.Child).Children.OfType<RadioButton>().Last().IsChecked = true;
        Navigate(0);
        click(Russian);
        Navigate(StatisticsIndex);
        click(English);
        selector = ((DockPanel)Page.Children[0]).Children.OfType<PeriodSelector>().Single();
        var isWeek = ((StackPanel)selector.Child).Children.OfType<RadioButton>().Last().IsChecked == true;
        if (!isWeek || _usagePeriod != UsagePeriod.Week || _dirty) throw new InvalidOperationException("Statistics period lost.");
    }

    private void CheckCoolingDraft(Action<Button> click)
    {
        Navigate(3);
        if (_readMode!() is not { Curve: null, Fan: FanMode.Auto, GpuLimit: "0" })
            throw new InvalidOperationException("Default cooling settings are wrong.");
        var draft = _readMode() with { GpuLimit = "7", Fan = FanMode.Maximum, Curve = [1, 2, 3, 4, 5, 6, 8, 9, 10, 10] };
        Page.Children.Clear();
        Actions.Children.Clear();
        ModePage(ModeView.For(PowerMode.Game), draft);
        Changed();
        click(Russian);
        click(English);
        var kept = _readMode();
        if (!_dirty || kept.GpuLimit != "7" || kept.Fan != FanMode.Maximum || !FanCurve.Same(kept.Curve, draft.Curve))
            throw new InvalidOperationException("Cooling draft lost.");
        Navigate(0);
        if (_readMode!().GpuLimit != "0") throw new InvalidOperationException("Integrated mode has an RTX limit.");
    }
}
#endif
