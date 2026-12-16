using System.Windows.Input;

namespace PowerModes.Tray;

public sealed partial class SettingsWindow
{
    private void ModePage(ModeView mode)
    {
        var value = _app.State.Config.Modes[mode.Id];
        var defaults = ModeSettings.Defaults[mode.Id];
        _useMode = Ui.Action("Включить", async (_, _) => await _app.Send(new("setMode", mode.Id)));
        _useMode.Padding = new(12, 5, 12, 5);
        Head(mode.Name, mode.Description, _useMode, mode.Color);

        TextBlock Default(string text)
        {
            var label = Ui.Text("по умолч. " + text, 12, "Muted");
            label.Width = 105;
            label.TextAlignment = TextAlignment.Right;
            return label;
        }
        TextBox Number(string name, string hint, int number, int standard, string suffix)
        {
            var box = new TextBox
            {
                Width = 76,
                Height = 33,
                Text = number.ToString(),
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
            var standardText = Default(standard ? "вкл" : "выкл");
            void Highlight() => standardText.Foreground = Ui.Brush(check.IsChecked != standard ? "Accent" : "Muted");
            Highlight();
            check.Click += (_, _) => { Highlight(); Changed(); };
            Field(title, hint, Ui.Row(check, standardText));
            return check;
        }

        var temp = Number("Предел температуры CPU", "От 40 до 80 °C", value.TemperatureLimitC, defaults.TemperatureLimitC, "°C");
        var watts = Number("Длительная мощность", "STAPM / Slow · от 5 до 65 Вт", value.SustainedWatts, defaults.SustainedWatts, "Вт");
        var peak = Number("Пиковая мощность", "Кратковременная нагрузка · до 65 Вт", value.PeakWatts, defaults.PeakWatts, "Вт");
        var boost = Switch("Буст", "Частота выше базовых 3,8 ГГц", value.BoostEnabled, defaults.BoostEnabled);
        var freq = Number("Макс. частота CPU", "800–5400 МГц или 0 без ограничения", value.MaximumFrequencyMhz, defaults.MaximumFrequencyMhz, "МГц");
        var battery = Switch("Разрешить от батареи", mode.Id switch
        {
            PowerMode.Idle => "Этот режим доступен всегда",
            PowerMode.Max => "Для этого режима требуется питание от сети",
            _ => "Доступность режима при отключении питания"
        }, value.AllowedOnBattery, defaults.AllowedOnBattery, mode.Id is not (PowerMode.Idle or PowerMode.Max));

        Footer("Сбросить режим", async (_, _) => await Save(new("resetMode", mode.Id), "Исходные значения восстановлены"));
        Footer("Сохранить", async (_, _) =>
        {
            if (!int.TryParse(temp.Text, out var t) || t is < 40 or > 80) { Invalid(temp, "Температура от 40 до 80 °C"); return; }
            if (!int.TryParse(watts.Text, out var w) || w is < 5 or > 65) { Invalid(watts, "Мощность от 5 до 65 Вт"); return; }
            if (!int.TryParse(peak.Text, out var p) || p < w || p > 65) { Invalid(peak, $"Пиковая мощность от {w} до 65 Вт"); return; }
            if (!int.TryParse(freq.Text, out var f) || (f != 0 && f is < 800 or > 5400)) { Invalid(freq, "Допустимо 0 или 800–5400 МГц"); return; }
            await Save(new("saveModeSettings", mode.Id, new(t, w, p, boost.IsChecked == true, f, battery.IsChecked == true)));
        }, true);
    }

    private void Invalid(TextBox field, string message)
    {
        Notice(message, "Danger");
        field.BorderBrush = Ui.Brush("Danger");
        field.Focus();
        field.SelectAll();
    }

    private void BehaviorPage()
    {
        var behavior = _app.State.Config.Behavior;
        Head("Поведение", "Запуск Windows, питание и уведомления.");
        var startup = new CheckBox { IsChecked = behavior.StartWithWindows };
        var boot = Ui.Choose(behavior.ModeAfterBoot);
        var notifications = new CheckBox { IsChecked = behavior.Notifications };
        Ui.Label(startup, "Запускать вместе с Windows");
        Ui.Label(boot, "Режим после включения");
        Ui.Label(notifications, "Уведомления при смене режима");
        Field("Запускать вместе с Windows", _app.State.Simulated ? "В симуляции автозапуск Windows не меняется" : "Открывать в области уведомлений", startup);
        Field("Режим после включения", "После сна сохраняется предыдущий режим", boot);
        Field("Уведомления при смене режима", "Показывать в углу экрана на 2 секунды", notifications);
        Field("Переключить режим по кругу", "Изменить в разделе «Горячие клавиши»", Ui.Action(Ui.KeyName(behavior.Binding), (_, _) =>
        {
            if (_dirty) AskToDiscard(6);
            else Navigate(6);
        }));
        startup.Click += (_, _) => Changed();
        notifications.Click += (_, _) => Changed();
        boot.SelectionChanged += (_, _) => Changed();
        Footer("Сохранить", async (_, _) => await Save(new("saveBehavior", Behavior: behavior with
        {
            StartWithWindows = startup.IsChecked == true,
            Notifications = notifications.IsChecked == true,
            ModeAfterBoot = (PowerMode)boot.SelectedIndex
        })), true);
    }

    private Hotkey _newKey = new();
    private Button? _keyButton;

    private void HotkeysPage()
    {
        var behavior = _app.State.Config.Behavior;
        _newKey = behavior.Binding;
        Head("Горячие клавиши", "Переключайте режимы по кругу, даже когда панель закрыта.");
        _keyButton = Ui.Action(Ui.KeyName(_newKey), (_, _) =>
        {
            _capturing = true;
            _app.SetCapture(true);
            _keyButton!.Content = "Нажмите клавиши…";
            _keyButton.Focus();
            Notice("Esc отменяет ввод");
        });
        _keyButton.FontFamily = Ui.Resource<FontFamily>("Numbers");
        _keyButton.MinWidth = 169;
        _keyButton.LostKeyboardFocus += (_, _) => EndCapture();
        Field("Переключить режим", "Нажмите кнопку и введите новое сочетание", _keyButton);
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
                Child = new StackPanel { Children = { Ui.Dot(mode.Color, 13), label } }
            });
        }
        Page.Children.Add(order);
        var hint = Ui.Text("При работе от батареи недоступные режимы пропускаются.\n\nКлавиша Fn на этом ноутбуке пока не проверена. Вместо неё используется Ctrl + Alt + Ё (клавиша под Esc). Обычное нажатие Ё остаётся свободным.", 13, "Muted");
        hint.TextWrapping = TextWrapping.Wrap;
        Page.Children.Add(hint);
        Footer("По умолчанию", (_, _) => { _newKey = new(); _keyButton.Content = Ui.KeyName(_newKey); Changed(); });
        Footer("Сохранить", async (_, _) =>
        {
            EndCapture();
            if (!_app.CanRegister(_newKey)) { Notice("Сочетание уже занято", "Danger"); return; }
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
        if (!combo.Valid) { Notice("Нужны модификатор и буква, цифра или F-клавиша", "Danger"); return; }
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
