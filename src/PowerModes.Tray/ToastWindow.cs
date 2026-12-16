using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace PowerModes.Tray;

public sealed class ToastWindow : Window
{
    public ToastWindow(Status state, double above)
    {
        var mode = ModeView.For(state.Decision.EffectiveMode);
        Style = Ui.Resource<Style>("Floating");
        Title = "PowerModes";
        Width = 365;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        var number = Ui.Text(mode.Number, 20, "AccentInk", true);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        var mark = new Border { Background = mode.Color, Child = number, Width = 36, Height = 36, CornerRadius = new(8), Margin = new(0, 0, 13, 0) };
        var title = Ui.Text(mode.Name + (state.Simulated ? "  ·  Симуляция" : " режим"), 15, bold: true);
        var limits = Ui.Text(ModeView.Limits(state.Config.Modes[mode.Id]), 13, "Muted");
        limits.Margin = new(0, 2, 0, 0);
        Content = new Border
        {
            Style = Ui.Resource<Style>("PopupPanel"),
            Padding = new(14, 12, 14, 12),
            Child = Ui.Row(mark, new StackPanel { Children = { title, limits } })
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x20 | 0x80);
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Close();
        Closed += (_, _) => timer.Stop();
        Loaded += (_, _) => { Ui.Place(this, above); timer.Start(); };
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(nint handle, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint handle, int index, int value);
}

internal static class TrayArt
{
    public static Drawing.Icon Icon(ModeView mode)
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using var g = Drawing.Graphics.FromImage(bitmap);
        g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var color = mode.Color.Color;
        using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(color.R, color.G, color.B));
        using var path = new Drawing.Drawing2D.GraphicsPath();
        path.AddArc(0, 0, 14, 14, 180, 90);
        path.AddArc(17, 0, 14, 14, 270, 90);
        path.AddArc(17, 17, 14, 14, 0, 90);
        path.AddArc(0, 17, 14, 14, 90, 90);
        path.CloseFigure();
        g.FillPath(brush, path);
        g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new Drawing.Font("Segoe UI", 24, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
        using var format = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
        g.DrawString(mode.Number, font, Drawing.Brushes.Black, 16, 15, format);
        var handle = bitmap.GetHicon();
        try { using var borrowed = Drawing.Icon.FromHandle(handle); return (Drawing.Icon)borrowed.Clone(); }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
