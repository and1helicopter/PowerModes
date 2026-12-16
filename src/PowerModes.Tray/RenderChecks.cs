#if DEBUG
using System.Windows.Media.Imaging;

namespace PowerModes.Tray;

public partial class App
{
    // Offline rendering uses the same controls as the running app. No pipe, keys, sensors or registry.
    private void RenderChecks(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            Online = true;
            _registered = new();
            State = State with { Decision = new(PowerMode.Idle, PowerMode.Idle, "Выбран вручную"), Sensors = new(44, 9, 2100, false, null, null, 0) };
            var settings = new SettingsWindow(this);
            var menu = new MainWindow();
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
                using var file = File.Create(Path.Combine(folder, name + ".png"));
                png.Save(file);
            }

            menu.Refresh();
            Capture(menu, "idle");
            Capture(settings, "settings");
            State = State with
            {
                Decision = new(PowerMode.Light, PowerMode.Game, "из-за Cyberpunk2077.exe"),
                Running = ["Cyberpunk 2077"],
                Sensors = new(74, 48, 3800, true, 68, 72, 95)
            };
            menu.Refresh();
            Capture(menu, "game");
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
            Shutdown();
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(folder, "error.log"), ex.ToString());
            Shutdown(1);
        }
    }
}
#endif
