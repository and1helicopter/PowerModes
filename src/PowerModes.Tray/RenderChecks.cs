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
                State = initial with { Decision = new(PowerMode.Idle, PowerMode.Idle, "Выбран вручную"), Sensors = new(44, 9, 2100, false, null, null, 0) };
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
                    Sensors = new(74, 48, 3800, true, 68, 72, 95)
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
    }
}
#endif
