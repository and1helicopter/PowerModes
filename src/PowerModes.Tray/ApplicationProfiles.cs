using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow
{
    private string _filter = "";
    private double _scroll;
    private static string[] Gpus => [S.NoChange, S.Integrated, "NVIDIA"];

    private void AppsPage()
    {
        _shownRules = _app.State.Config.Rules;
        var search = new TextBox { Width = 177, Text = _filter, Height = 33, ToolTip = S.SearchGame };
        Ui.Label(search, S.SearchApps);
        var glass = Icons.Icon(Icons.Search, 15);
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new(9, 0, 0, 0);
        search.Padding = new(30, 5, 8, 5);
        var placeholder = Ui.Text(S.SearchList, 13, "Muted");
        placeholder.Margin = new(31, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        Head(S.Apps, S.AppsHint,
            new Grid { Children = { search, glass, placeholder } });
        Page.Children.Add(Columns(Ui.Text(S.App, 12, "Muted"), Ui.Text(S.Mode, 12, "Muted"),
            Ui.Text(S.Gpu, 12, "Muted"), new Border()));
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
                var icon = AppIcons.For(rule.ExecutablePath);
                var name = Ui.Action(new DockPanel { Children = { icon, text } }, async (_, _) => await Browse(rule), "Plain");
                name.Padding = new(2, 2, 5, 2);
                name.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                name.ToolTip = (rule.ExecutablePath ?? rule.FileName ?? rule.Name) + "\n" +
                    (rule.MatchByName || rule.ExecutablePath == null ? S.MatchNameHint : S.ClickExe);
                Ui.Label(name, Locale.Format(S.BrowseFor, rule.Name));
                var mode = Ui.Choose(rule.Mode, 156);
                var gpu = new ComboBox { Width = 125, ItemsSource = Gpus, SelectedIndex = (int)rule.Gpu };
                var delete = Ui.Action(Icons.Icon(Icons.Delete, 16), async (_, _) =>
                {
                    await UpdateRules(_shownRules.Where(r => r != rule).ToArray(), S.Deleted);
                }, "Plain");
                Ui.Label(mode, Locale.Format(S.AppMode, rule.Name));
                Ui.Label(gpu, Locale.Format(S.AppGpu, rule.Name));
                Ui.Label(delete, Locale.Format(S.DeleteApp, rule.Name));
                delete.ToolTip = S.DeleteProfile;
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
                var empty = Ui.Text(_shownRules.Length == 0 ? S.NoRules : S.NoApps, 14, "Muted");
                empty.Margin = new(0, 32, 0, 0);
                table.Children.Add(empty);
            }
        }

        Populate();
        search.TextChanged += (_, _) => { Populate(); Refresh(); Scroller.ScrollToTop(); };
        Scroller.ScrollToVerticalOffset(_scroll);
        _scroll = 0;
        if (_shownRules.Length > 0) Notice(S.BindHint);
        Footer(S.Browse, Icons.Folder, async (_, _) => await Browse(null));
        Footer(S.FromRunning, Icons.AddApp, async (_, _) =>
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
        var dialog = new OpenFileDialog { Filter = S.FileFilter + "|*.exe", CheckFileExists = true, Title = S.SelectApp };
        if (dialog.ShowDialog(this) == true) await Add(dialog.FileName, rule);
    }

    private async Task Add(string path, AppRule? selected)
    {
        if (!Configuration.IsLocalExecutable(path)) { Notice(S.LocalExe, "Danger"); return; }
        if (_shownRules.Any(r => r != selected && string.Equals(r.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            Notice(S.AlreadyAdded, "Accent");
            return;
        }
        if (selected == null && AppRuleMatcher.MatchOne(_shownRules, path) is { ExecutablePath: null } pending)
            selected = pending;
        if (selected != null) await Replace(selected, selected with
        {
            ExecutablePath = path,
            ImageName = Path.GetFileName(path),
            MatchByName = false
        });
        else
        {
            _filter = "";
            await UpdateRules([.. _shownRules, new AppRule(Path.GetFileNameWithoutExtension(path), path, PowerMode.Game, GpuPreference.Unchanged)], S.Added, true);
        }
    }

    private Task<bool> Replace(AppRule old, AppRule value) =>
        UpdateRules(_shownRules.Select(rule => rule == old ? value : rule).ToArray(), S.Saved);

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
        Title = S.PickProcess;
        Style = Ui.Resource<Style>("Frame");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 570;
        Height = 490;
        MinWidth = 400;
        MinHeight = 300;
        var root = new DockPanel { Margin = new(16) };
        var search = new TextBox { ToolTip = S.Search, Margin = new(0, 10, 0, 10) };
        Ui.Label(search, S.SearchProcess);
        var title = Ui.Text(S.RunningApps, 18, bold: true);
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
                var choose = Ui.Action(new DockPanel { Children = { AppIcons.For(path, false), label } }, (_, _) => { Selected = path; DialogResult = true; }, "Plain");
                choose.ToolTip = path;
                Ui.Label(choose, Path.GetFileName(path));
                choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                list.Children.Add(choose);
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text(S.NoProcesses, 13, "Muted"));
        }
        search.TextChanged += (_, _) => Render();
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Loaded += async (_, _) =>
        {
            search.Focus();
            list.Children.Add(Ui.Text(S.LoadingProcesses, 13, "Muted"));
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
