using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow
{
    private string _filter = "";
    private double _scroll;
    private static readonly string[] Gpus = ["Не менять", "Встроенная", "NVIDIA"];

    private void AppsPage()
    {
        _shownRules = _app.State.Config.Rules;
        var search = new TextBox { Width = 177, Text = _filter, Height = 33, ToolTip = "Поиск по игре или .exe" };
        Ui.Label(search, "Поиск приложений");
        var placeholder = Ui.Text("Поиск по списку", 13, "Muted");
        placeholder.Margin = new(10, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        Head("Приложения", "Если запущено несколько приложений, действует самый мощный из их режимов.",
            new Grid { Children = { search, placeholder } });
        Page.Children.Add(Columns(Ui.Text("Приложение", 12, "Muted"), Ui.Text("Режим", 12, "Muted"),
            Ui.Text("Видеокарта", 12, "Muted"), new Border()));
        var table = new StackPanel();
        Page.Children.Add(table);
        void Populate()
        {
            table.Children.Clear();
            _indicators.Clear();
            placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            _filter = search.Text;
            foreach (var rule in _shownRules
                .Where(r => $"{r.Name} {r.ExecutablePath ?? r.FileName}".Contains(_filter.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => _app.State.Running.Contains(r.ExecutablePath ?? r.Name))
                .ThenByDescending(r => r.ExecutablePath != null))
            {
                var status = Ui.Text("", 11, "Muted");
                _indicators[rule] = status;
                var text = new StackPanel { Children = { Ui.Text(rule.Name, 13), status } };
                var icon = Ui.Glyph("\uE8A7", 16);
                icon.Margin = new(0, 0, 9, 0);
                var name = Ui.Action(new DockPanel { Children = { icon, text } }, async (_, _) => await Browse(rule), "Plain");
                name.Padding = new(2, 2, 5, 2);
                name.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                name.ToolTip = (rule.ExecutablePath ?? rule.FileName ?? rule.Name) + "\nНажмите, чтобы выбрать файл .exe";
                Ui.Label(name, "Выбрать файл для " + rule.Name);
                var mode = Ui.Choose(rule.Mode, 156);
                var gpu = new ComboBox { Width = 125, ItemsSource = Gpus, SelectedIndex = (int)rule.Gpu };
                var delete = Ui.Action(Ui.Glyph("\uE74D", 15), async (_, _) =>
                {
                    await UpdateRules(_shownRules.Where(r => r != rule).ToArray(), "Удалено");
                }, "Plain");
                Ui.Label(mode, "Режим " + rule.Name);
                Ui.Label(gpu, "Видеокарта " + rule.Name);
                Ui.Label(delete, "Удалить " + rule.Name);
                delete.ToolTip = "Удалить профиль";
                table.Children.Add(Columns(name, mode, gpu, delete));
                mode.SelectionChanged += async (_, _) =>
                {
                    if (_busy || mode.SelectedIndex < 0 || (PowerMode)mode.SelectedIndex == rule.Mode) return;
                    if (!await Replace(rule, rule with { Mode = (PowerMode)mode.SelectedIndex })) mode.SelectedIndex = (int)rule.Mode;
                };
                gpu.SelectionChanged += async (_, _) =>
                {
                    if (_busy || gpu.SelectedIndex < 0 || (GpuPreference)gpu.SelectedIndex == rule.Gpu) return;
                    if (!await Replace(rule, rule with { Gpu = (GpuPreference)gpu.SelectedIndex })) gpu.SelectedIndex = (int)rule.Gpu;
                };
            }
            if (table.Children.Count == 0)
            {
                var empty = Ui.Text("Нет подходящих приложений", 14, "Muted");
                empty.Margin = new(0, 32, 0, 0);
                table.Children.Add(empty);
            }
        }

        Populate();
        search.TextChanged += (_, _) => { Populate(); Refresh(); Scroller.ScrollToTop(); };
        Scroller.ScrollToVerticalOffset(_scroll);
        _scroll = 0;
        Notice("Нажмите на название, чтобы указать .exe");
        Footer("+ Выбрать .exe", async (_, _) => await Browse(null));
        Footer("+ Из запущенных", async (_, _) =>
        {
            var dialog = new ProcessPicker { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Selected != null) await Add(dialog.Selected, null);
        }, true);
    }

    private static Border Columns(FrameworkElement app, FrameworkElement mode, FrameworkElement gpu, FrameworkElement action)
    {
        var grid = new Grid();
        foreach (var width in new[] { double.NaN, 166, 135, 30 })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = double.IsNaN(width) ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        foreach (var child in new[] { app, mode, gpu, action })
        {
            Grid.SetColumn(child, grid.Children.Count);
            child.VerticalAlignment = VerticalAlignment.Center;
            child.HorizontalAlignment = child == app ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            grid.Children.Add(child);
        }
        return new Border { Child = grid, Padding = new(0, 5, 0, 5), BorderBrush = Ui.Brush("Line"), BorderThickness = new(0, 0, 0, 1) };
    }

    private async Task Browse(AppRule? rule)
    {
        var dialog = new OpenFileDialog { Filter = "Приложения (*.exe)|*.exe", CheckFileExists = true, Title = "Выбрать приложение" };
        if (dialog.ShowDialog(this) == true) await Add(dialog.FileName, rule);
    }

    private async Task Add(string path, AppRule? selected)
    {
        if (!Configuration.IsLocalExecutable(path)) { Notice("Выберите локальный файл .exe", "Danger"); return; }
        if (_shownRules.Any(r => string.Equals(r.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            Notice("Профиль уже существует", "Accent");
            return;
        }
        selected ??= _shownRules.FirstOrDefault(r => r.ExecutablePath == null && string.Equals(r.ImageName, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
        if (selected != null) await Replace(selected, selected with { ExecutablePath = path, ImageName = Path.GetFileName(path) });
        else
        {
            _filter = "";
            await UpdateRules([.. _shownRules, new AppRule(Path.GetFileNameWithoutExtension(path), path, PowerMode.Game, GpuPreference.Unchanged)], "Добавлено", true);
        }
    }

    private Task<bool> Replace(AppRule old, AppRule value) =>
        UpdateRules(_shownRules.Select(rule => rule == old ? value : rule).ToArray(), "Сохранено");

    private Task<bool> UpdateRules(AppRule[] rules, string message, bool top = false)
    {
        _scroll = top ? 0 : Scroller.VerticalOffset;
        return Save(new("saveRules", Rules: rules), message);
    }
}

internal sealed class ProcessPicker : Window
{
    public string? Selected { get; private set; }

    public ProcessPicker()
    {
        Title = "Выбрать запущенное приложение";
        Style = Ui.Resource<Style>("Frame");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 570;
        Height = 490;
        MinWidth = 400;
        MinHeight = 300;
        var root = new DockPanel { Margin = new(16) };
        var search = new TextBox { ToolTip = "Поиск", Margin = new(0, 10, 0, 10) };
        Ui.Label(search, "Поиск процесса");
        var title = Ui.Text("Запущенные приложения", 18, bold: true);
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        DockPanel.SetDock(search, Dock.Top);
        root.Children.Add(search);
        var list = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        string[] paths = [];
        void Render()
        {
            list.Children.Clear();
            foreach (var path in paths.Where(path => path.Contains(search.Text, StringComparison.OrdinalIgnoreCase)))
            {
                var label = new StackPanel { Children = { Ui.Text(Path.GetFileName(path)), Ui.Text(path, 12, "Muted") } };
                var choose = Ui.Action(label, (_, _) => { Selected = path; DialogResult = true; }, "Plain");
                choose.ToolTip = path;
                choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                list.Children.Add(choose);
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("Нет подходящих процессов", 13, "Muted"));
        }
        search.TextChanged += (_, _) => Render();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Loaded += async (_, _) =>
        {
            search.Focus();
            list.Children.Add(Ui.Text("Поиск процессов…", 13, "Muted"));
            paths = await Task.Run(Processes);
            Render();
        };
    }

    private static string[] Processes()
    {
        using var current = Process.GetCurrentProcess();
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id != current.Id && p.SessionId == current.SessionId &&
                        p.MainModule?.FileName is { } path && Configuration.IsLocalExecutable(path)) paths.Add(path);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        return paths.OrderBy(p => Path.GetFileName(p)).ToArray();
    }
}
