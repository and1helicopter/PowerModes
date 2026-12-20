using System.Windows.Input;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow
{
    // Preserve even partially typed numbers while the translated controls are rebuilt.
    private sealed record ModeDraft(string Temperature, string Watts, string Peak, bool Boost, string Frequency, bool Battery,
        string GpuLimit, FanMode Fan, int[]? Curve);
    private Func<ModeDraft>? _readMode;
    private Func<BehaviorSettings>? _readBehavior;

    private void ModePage(ModeView mode, ModeDraft? draft)
    {
        var value = _app.State.Config.Modes[mode.Id];
        var defaults = ModeSettings.Defaults[mode.Id];
        _useMode = Ui.Action(S.Activate, async (_, _) => await _app.Send(new("setMode", mode.Id)));
        _useMode.Padding = new(12, 5, 12, 5);
        Head(mode.Name, mode.Description, _useMode, mode);

        TextBlock Default(string text)
        {
            var label = Ui.Text(Locale.Format(S.DefaultValue, text), 12, "Muted");
            label.Width = 105;
            label.TextAlignment = TextAlignment.Right;
            return label;
        }
        TextBox Number(string name, string hint, string number, int standard, string suffix)
        {
            var box = new TextBox
            {
                Width = 76,
                Height = 33,
                Text = number,
                FontSize = 15,
                MaxLength = 5,
                TextAlignment = TextAlignment.Right,
                FontFamily = Ui.Resource<FontFamily>("Numbers")
            };
            Ui.Label(box, name);
            var unit = Ui.Text(suffix, 13, "Muted");
            unit.Width = 37;
            unit.Margin = new(8, 0, 0, 0);
            Field(name, hint, Ui.Row(box, unit, Default(standard.ToString())));
            void Highlight()
            {
                var changed = box.Text != standard.ToString();
                box.Foreground = Ui.Brush(changed ? "Accent" : "Ink");
                if (changed) box.BorderBrush = Ui.Brush("Accent");
                else box.ClearValue(BorderBrushProperty);
            }
            Highlight();
            box.GotKeyboardFocus += (_, _) => box.SelectAll();
            box.TextChanged += (_, _) => { Highlight(); Changed(); };
            return box;
        }
        CheckBox Switch(string title, string hint, bool enabled, bool standard, bool editable = true)
        {
            var check = new CheckBox { IsChecked = enabled, IsEnabled = editable };
            Ui.Label(check, title);
            var standardText = Default(standard ? S.On : S.Off);
            void Highlight() => standardText.Foreground = Ui.Brush(check.IsChecked != standard ? "Accent" : "Muted");
            Highlight();
            check.Click += (_, _) => { Highlight(); Changed(); };
            Field(title, hint, Ui.Row(check, standardText));
            return check;
        }

        var temp = Number(S.Temperature, S.TemperatureHint, draft?.Temperature ?? value.TemperatureLimitC.ToString(), defaults.TemperatureLimitC, "°C");
        var watts = Number(S.Sustained, S.SustainedHint, draft?.Watts ?? value.SustainedWatts.ToString(), defaults.SustainedWatts, S.Watt);
        var peak = Number(S.Peak, S.PeakHint, draft?.Peak ?? value.PeakWatts.ToString(), defaults.PeakWatts, S.Watt);
        var boost = Switch(S.Boost, S.BoostHint, draft?.Boost ?? value.BoostEnabled, defaults.BoostEnabled);
        var freq = Number(S.Frequency, S.FrequencyHint, draft?.Frequency ?? value.MaximumFrequencyMhz.ToString(), defaults.MaximumFrequencyMhz, S.MHz);
        var gpuLimit = mode.Id.UsesRtx()
            ? Number(S.GpuLimit, S.GpuLimitHint, draft?.GpuLimit ?? value.GpuTemperatureLimitC.ToString(), defaults.GpuTemperatureLimitC, "°C")
            : null;
        var fan = new ComboBox
        {
            Width = 148,
            ItemsSource = new[] { S.FanAuto, S.FanCustom, S.FanMaximum },
            SelectedIndex = (int)(draft?.Fan ?? value.Fan)
        };
        Ui.Label(fan, S.Fans);
        Field(S.Fans, S.FansHint, Ui.Row(fan, Default(S.FanAuto)));
        var storedCurve = draft?.Curve ?? value.FanCurve;
        var curve = new FanCurveEditor(storedCurve ?? [.. FanCurve.Default]);
        var curveSection = AddCurveSection(curve);
        void ShowFan()
        {
            fan.Foreground = Ui.Brush(fan.SelectedIndex == (int)defaults.Fan ? "Ink" : "Accent");
            curveSection.Visibility = fan.SelectedIndex == (int)FanMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowFan();
        fan.SelectionChanged += (_, _) =>
        {
            ShowFan();
            Changed();
        };
        curve.Changed += Changed;
        // An untouched curve of a mode that never used one stays absent.
        int[]? SelectedCurve() => storedCurve != null || fan.SelectedIndex == (int)FanMode.Custom
            || !FanCurve.Same(curve.Levels, [.. FanCurve.Default]) ? curve.Levels : null;

        var battery = Switch(S.AllowBattery, mode.Id switch
        {
            PowerMode.Idle => S.AlwaysAvailable,
            PowerMode.Max => S.NeedsAC,
            _ => S.BatteryHint
        }, draft?.Battery ?? value.AllowedOnBattery, defaults.AllowedOnBattery, mode.Id is not (PowerMode.Idle or PowerMode.Max));

        _readMode = () => new(temp.Text, watts.Text, peak.Text, boost.IsChecked == true, freq.Text, battery.IsChecked == true,
            gpuLimit?.Text ?? "0", (FanMode)fan.SelectedIndex, SelectedCurve());
        Footer(S.ResetMode, Icons.Reset, async (_, _) => await Save(new("resetMode", mode.Id), S.ResetDone));
        Footer(S.Save, Icons.Save, async (_, _) =>
        {
            if (!int.TryParse(temp.Text, out var t) || t is < 40 or > 80) { Invalid(temp, S.BadTemperature); return; }
            if (!int.TryParse(watts.Text, out var w) || w is < 5 or > 65) { Invalid(watts, S.BadPower); return; }
            if (!int.TryParse(peak.Text, out var p) || p < w || p > 65) { Invalid(peak, Locale.Format(S.BadPeak, w)); return; }
            if (!int.TryParse(freq.Text, out var f) || (f != 0 && f is < 800 or > 5400)) { Invalid(freq, S.BadFrequency); return; }
            var limit = 0;
            if (gpuLimit != null && (!int.TryParse(gpuLimit.Text, out limit) || (limit != 0 && limit is < 75 or > 87)))
            {
                Invalid(gpuLimit, S.BadGpuLimit);
                return;
            }
            await Save(new("saveModeSettings", mode.Id, new(t, w, p, boost.IsChecked == true, f, battery.IsChecked == true,
                (FanMode)fan.SelectedIndex, SelectedCurve(), limit)));
        }, true);
    }

    private Border AddCurveSection(FanCurveEditor editor)
    {
        var title = Ui.Text(S.FanCurve);
        title.Margin = new(0, 9, 0, 0);
        return AddSection(new StackPanel { Children = { title, Ui.Text(S.FanCurveHint, 12, "Muted"), editor } });
    }

    private void Invalid(TextBox field, string message)
    {
        Notice(message, "Danger");
        field.BorderBrush = Ui.Brush("Danger");
        field.Focus();
        field.SelectAll();
    }

    private void BehaviorPage(BehaviorSettings? draft)
    {
        var behavior = draft ?? _app.State.Config.Behavior;
        Head(S.Behavior, S.BehaviorHint);
        var startup = new CheckBox { IsChecked = behavior.StartWithWindows };
        var boot = Ui.Choose(behavior.ModeAfterBoot);
        var notifications = new CheckBox { IsChecked = behavior.Notifications };
        Ui.Label(startup, S.Startup);
        Ui.Label(boot, S.BootMode);
        Ui.Label(notifications, S.Notifications);
        Field(S.Startup, _app.State.Simulated ? S.StartupPreview : S.StartupHint, startup);
        Field(S.BootMode, S.BootHint, boot);
        Field(S.Notifications, S.NotificationHint, notifications);
        Field(S.CycleModes, S.ChangeHotkey, Ui.Action(Ui.KeyName(behavior.Binding), (_, _) =>
        {
            if (_dirty) AskToDiscard(6);
            else Navigate(6);
        }));
        startup.Click += (_, _) => Changed();
        notifications.Click += (_, _) => Changed();
        boot.SelectionChanged += (_, _) => Changed();
        _readBehavior = () => behavior with
        {
            StartWithWindows = startup.IsChecked == true,
            Notifications = notifications.IsChecked == true,
            ModeAfterBoot = (PowerMode)boot.SelectedIndex
        };
        Footer(S.Save, Icons.Save, async (_, _) => await Save(new("saveBehavior", Behavior: _readBehavior())), true);
    }

    private Hotkey _newKey = new();
    private Button? _keyButton;

    private void HotkeysPage(bool keepChanges)
    {
        var behavior = _app.State.Config.Behavior;
        if (!keepChanges) _newKey = behavior.Binding;
        Head(S.Hotkeys, S.HotkeysHint);
        _keyButton = Ui.Action(Ui.KeyName(_newKey), (_, _) =>
        {
            _capturing = true;
            _app.SetCapture(true);
            _keyButton!.Content = S.PressKeys;
            _keyButton.Focus();
            Notice(S.CancelCapture);
        });
        _keyButton.FontFamily = Ui.Resource<FontFamily>("Numbers");
        _keyButton.MinWidth = 169;
        _keyButton.LostKeyboardFocus += (_, _) => EndCapture();
        Field(S.SwitchMode, S.HotkeyHint, _keyButton);
        var order = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5, Margin = new(0, 24, 0, 13) };
        foreach (var mode in ModeView.All)
        {
            var label = Ui.Text(mode.Short, 13);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new(0, 7, 0, 0);
            order.Children.Add(new Border
            {
                Background = Ui.Brush("Raised"),
                CornerRadius = new(6),
                Margin = new(3, 0, 3, 0),
                Padding = new(0, 11, 0, 11),
                Child = new StackPanel { Children = { mode.Icon(22), label } }
            });
        }
        Page.Children.Add(order);
        var hint = Ui.Text(S.KeyDetails, 13, "Muted");
        hint.TextWrapping = TextWrapping.Wrap;
        Page.Children.Add(hint);
        Footer(S.ResetShortcut, Icons.Reset, (_, _) => { _newKey = new(); _keyButton.Content = Ui.KeyName(_newKey); Changed(); });
        Footer(S.Save, Icons.Save, async (_, _) =>
        {
            EndCapture();
            if (!_app.CanRegister(_newKey)) { Notice(S.ShortcutBusy, "Danger"); return; }
            await Save(new("saveBehavior", Behavior: behavior with { Shortcut = _newKey }));
        }, true);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!_capturing)
        {
            if (e.Key == Key.Escape) Close();
            return;
        }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (key == Key.Escape) { EndCapture(); Notice(""); return; }
        var combo = new Hotkey((int)Keyboard.Modifiers, KeyInterop.VirtualKeyFromKey(key));
        if (!combo.Valid) { Notice(S.BadShortcut, "Danger"); return; }
        _newKey = combo;
        EndCapture();
        Changed();
    }

    private void EndCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _app.SetCapture(false);
        _keyButton!.Content = Ui.KeyName(_newKey);
    }
}
