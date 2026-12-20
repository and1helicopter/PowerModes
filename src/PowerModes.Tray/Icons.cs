using System.Collections.Concurrent;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace PowerModes.Tray;

// 24-unit line drawings keep the same outline weight at every Windows scale.
internal static class Icons
{
    public const string Moon = "M20.9 14A9 9 0 0 1 10 3.1A9 9 0 1 0 20.9 14Z";
    public const string Leaf = "M20.5 3C16 7 8 3 4.8 10.2A7 7 0 0 0 14 19C20.8 16 21 9.5 20.5 3Z M3 21C7 15 12 13.5 15.5 10";
    public const string Gauge = "M3.5 18A10 10 0 1 1 20.5 18H3.5Z M12 14L16 9 M6 13H7 M8 8L8.7 8.7 M12 6V7 M17 13H18";
    public const string Gamepad = "M8 6H16C19 6 20 7 21 12L22 17C22.4 20 19.8 21 18 19L15 16H9L6 19C4.2 21 1.6 20 2 17L3 12C4 7 5 6 8 6Z M6 11H10 M8 9V13 M15 12H15.3 M17.5 10H17.8";
    public const string Bolt = "M14 2L3 14H11L9.8 22L21 9H13Z";
    public const string Globe = "M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12Z M2 12H22 M12 2C6 8 6 16 12 22C18 16 18 8 12 2Z";
    public const string Grid = "M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z";
    public const string Keyboard = "M4 5H20Q22 5 22 7V17Q22 19 20 19H4Q2 19 2 17V7Q2 5 4 5Z M6 9H6.1 M10 9H10.1 M14 9H14.1 M18 9H18.1 M6 12H6.1 M10 12H10.1 M14 12H14.1 M18 12H18.1 M8 15.5H16";
    public const string Sliders = "M3 7H7 M13 7H21 M3 17H11 M17 17H21 M7 7A3 3 0 1 0 13 7A3 3 0 1 0 7 7 M11 17A3 3 0 1 0 17 17A3 3 0 1 0 11 17";
    public const string LineChart = "M3 3V21H21 M6.5 15.5L10.5 10L14.5 13L20 6";
    public const string Settings = "M10 2H14L15 5L17 6L20 5L22 9L19.7 11V13L22 15L20 19L17 18L15 19L14 22H10L9 19L7 18L4 19L2 15L4.3 13V11L2 9L4 5L7 6L9 5Z M8.5 12A3.5 3.5 0 1 0 15.5 12A3.5 3.5 0 1 0 8.5 12";
    public const string Exit = "M12 2V11 M6 5A9 9 0 1 0 18 5";
    public const string Reset = "M4 5V11H10 M4 11A8.5 8.5 0 1 1 5 17";
    public const string Check = "M4 12L9 17L20 6";
    public const string Play = "M6 3L20 12L6 21Z";
    public const string Save = "M4 3H16L21 8V21H3V3H4 M8 3V9H16V3 M8 21V14H16V21";
    public const string Battery = "M4 6H18Q20 6 20 8V16Q20 18 18 18H4Q2 18 2 16V8Q2 6 4 6Z M22 10V14 M6 10V14 M10 10V14";
    public const string Plug = "M9 2V7 M15 2V7 M5 7H19 M6 7V10A6 6 0 0 0 18 10V7 M12 16V22";
    public const string Folder = "M2 7V5Q2 4 4 4H9L12 7H19Q21 7 21 9V10 M2 7V18Q2 20 4 20H19L22 10H6L3 20";
    public const string AddApp = "M11 20H4Q2 20 2 18V6Q2 4 4 4H19Q21 4 21 6V11 M2 9H21 M17 13V21 M13 17H21";
    public const string Delete = "M3 6H21 M6 6L7 21H17L18 6 M9 6V3H15V6 M10 10V17 M14 10V17";
    public const string Search = "M3 10A7 7 0 1 0 17 10A7 7 0 1 0 3 10 M15 15L21 21";
    public const string Cpu = "M5 5H19V19H5Z M9 9H15V15H9Z M9 2V5 M15 2V5 M9 19V22 M15 19V22 M2 9H5 M2 15H5 M19 9H22 M19 15H22";
    public const string Gpu = "M1.5 4H4V21 M4 6H22V17H4 M8 17V20H15V17 M10 11.5A3 3 0 1 0 16 11.5A3 3 0 1 0 10 11.5";
    public const string Memory = "M2 6H22V17H2Z M6 10V13 M10 10V13 M14 10V13 M18 10V13 M5 17V19 M9 17V19 M15 17V19 M19 17V19";

    public static DrawingImage Drawing(string path, Brush stroke)
    {
        var group = new DrawingGroup();
        using (var context = group.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            var pen = new Pen(stroke, 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            context.DrawGeometry(null, pen, Geometry.Parse(path));
        }
        var source = new DrawingImage(group);
        source.Freeze();
        return source;
    }

    public static Image Icon(string path, double size = 18, string color = "Muted") => Image(Drawing(path, Ui.Brush(color)), size);
    public static Image Image(ImageSource source, double size) => new()
    {
        Source = source,
        Width = size,
        Height = size,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        IsHitTestVisible = false
    };

    public static StackPanel Caption(string path, string caption, bool primary = false)
    {
        var icon = Icon(path, 16, primary ? "AccentInk" : "Ink");
        icon.Margin = new(0, 0, 7, 0);
        return Ui.Row(icon, new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center });
    }
}

internal static class AppIcons
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Workers = new(3);
    private static readonly Lazy<DrawingImage> Fallback = new(() => Icons.Drawing(Icons.Gamepad, Ui.Brush("Muted")));

    public static Image For(string? executable, bool game = true)
    {
        var image = game ? Icons.Image(Fallback.Value, 21) : Icons.Icon(Icons.Grid, 21);
        image.Margin = new(0, 0, 10, 0);
        if (executable != null && Configuration.IsLocalExecutable(executable))
        {
            image.Loaded += async (_, _) =>
            {
                var icon = await Cache.GetOrAdd(executable, path => new(() => LoadAsync(path))).Value;
                if (icon != null) image.Source = icon;
            };
        }
        return image;
    }

    private static async Task<ImageSource?> LoadAsync(string path)
    {
        await Workers.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                if (!File.Exists(path)) return null;
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon == null) return null;
                var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            });
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {
            return null;
        }
        finally { Workers.Release(); }
    }
}
