using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PowerModes.Tray;

public partial class App : Application
{
    internal static string DisplayVersion { get; } =
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(App).Assembly.GetName().Version?.ToString() ?? "";
    private static readonly string TrayTitle = $"PowerModes v{DisplayVersion}";
    private MainWindow _flyout = null!;
    private SettingsWindow? _settings;
    private ToastWindow? _toast;
    private Forms.NotifyIcon? _icon;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly SemaphoreSlim _serial = new(1);
    private readonly GpuSensors _gpu = new();
    internal UsageRecorder? Usage { get; private set; }
    internal GpuReadings Graphics { get; private set; } = new();
    private UserPreferences _prefs = null!;
    private HwndSource? _messages;
    private Hotkey? _registered;
    private bool _capturing;
    private bool _preview = true;
    private string _languageFile = null!;
    private EventWaitHandle? _wake;
    private RegisteredWaitHandle? _listen;
    private PowerMode? _iconMode;
    private string? _error;
    private string? _prefError;
    private string? _conflict;
    private long _checkConflict;
    private long _retryAfter;
    private bool _first = true;
    public bool Online { get; private set; }
    public bool Exiting { get; private set; }
    public string? Message => _error ?? StatusMessage() ?? _prefError ?? _conflict ??
        (Online && _registered == null && !_capturing ? S.HotkeyTaken : null);

    private string? StatusMessage()
    {
        var warning = State.Warning;
        if (Graphics.ActiveProcess is { } process && (warning == null || warning == Locale.Neutral(nameof(S.GpuWaiting))
            || warning == Locale.Neutral(nameof(S.IdleGpuFailed))))
            return Locale.Format(S.GpuProcess, process);
        return warning == null ? null : Locale.ServiceText(warning);
    }
    public Status State { get; private set; } =
        new(Configuration.Fresh(), new(PowerMode.Idle, PowerMode.Idle, ""), false, [], null, true);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
#if DEBUG
        if (e.Args is ["--render-check", var output])
        {
            RenderChecks(output);
            return;
        }
        if (e.Args is ["--usage-sample", var folder])
        {
            Shutdown(SampleUsage.Write(folder, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) ? 0 : 1);
            return;
        }
#endif
        _preview = !e.Args.Contains("--installed") || !UserPreferences.InstalledHere;
        _languageFile = Locale.FilePath(_preview);
        Locale.Apply(Locale.Read(_languageFile));
        State = State with { Simulated = _preview };
        _prefs = new(_preview);
        if (!_preview && e.Args.Contains("--restore-user"))
        {
            try { _prefs.Restore(); Shutdown(); }
            catch (Exception error) { Debug.WriteLine(error); MessageBox.Show(S.RestoreError, "PowerModes"); Shutdown(1); }
            return;
        }
        _wake = new(false, EventResetMode.AutoReset, @"Local\PowerModes.Tray." + (_preview ? "Preview" : "Legion"), out var first);
        if (!first) { _wake.Set(); Shutdown(); return; }
        Usage = new(UsageFiles.FolderPath(_preview));
        _flyout = new MainWindow();
        MainWindow = _flyout;
        _listen = ThreadPool.RegisterWaitForSingleObject(_wake, (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, Timeout.Infinite, false);
        _messages = new HwndSource(new HwndSourceParameters("PowerModes.Keys") { ParentWindow = new(-3) });
        _messages.AddHook(OnMessage);
        _icon = new Forms.NotifyIcon();
        _icon.MouseClick += (_, ev) =>
        {
            if (ev.Button is Forms.MouseButtons.Left or Forms.MouseButtons.Right)
                _flyout.Open(ev.Button == Forms.MouseButtons.Right);
        };
        UpdateIcon();
        _icon.Visible = true;
        _poll.Tick += async (_, _) => { if (_serial.CurrentCount != 0) await Send(new("status")); };
        await Send(new("status"));
        if (Exiting) return;
        if (e.Args.Contains("--settings") || e.Args.Length == 0) OpenSettings();
        if (e.Args.Contains("--flyout")) _flyout.Open(false);
        _poll.Start();
    }

    internal bool ChangeLanguage(string code)
    {
        if (!Locale.Save(_languageFile, code)) return false;
        Locale.Apply(code);
        _error = Online ? null : _preview ? S.PreviewOffline : S.Reconnecting;
        if (_prefError != null) _prefError = S.PrefsError;
        _conflict = null;
        _checkConflict = 0;
        _toast?.Close();
        _flyout.ReloadLanguage();
        UpdateIcon();
        return true;
    }

    public void ExitTray()
    {
        Exiting = true;
        Shutdown();
    }

    public void OpenSettings()
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow(this);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        _ = Send(new("status"));
    }

    private bool VisibleReadings => _flyout.IsFlyout || _settings is { IsVisible: true, WindowState: not WindowState.Minimized };

    // Without the approval NVML is never called, so there is no RTX power or frequency to record.
    internal bool IsNvidiaUnapproved => !_preview && !GpuSensors.IsApproved;

    private Request WithSensors(Request request)
    {
        var isVisible = VisibleReadings;
        return request with { Sensors = isVisible, CpuSensors = !isVisible && State.Decision.EffectiveMode.UsesRtx() };
    }

    // Returns no sensors when neither a window nor the recorder needs them.
    private async Task<(Telemetry? Sensors, GpuReadings Graphics)> ReadSensors(Status state)
    {
        var mode = state.Decision.EffectiveMode;
        // Gaming and Maximum are recorded in the background, other modes only while somebody looks.
        var isNeeded = VisibleReadings || mode.UsesRtx();
        if (!isNeeded || state.Sensors is not { } sensors) return (null, new());
        if (_preview) return (sensors, GpuReadings.Preview(sensors.NvidiaActive == true));
        return await Task.Run(() => _gpu.Sample(sensors, mode));
    }

    public async Task<bool> Send(Request request)
    {
        await _serial.WaitAsync();
        var now = DateTimeOffset.UtcNow;
        UsageSample? recorded = null;
        try
        {
            if (Exiting) return false;
            var reply = await Exchange(WithSensors(request));
            now = DateTimeOffset.UtcNow;
            if (reply.State == null || reply.State.Simulated != _preview)
            {
                _error = reply.Error is { } error ? Locale.ServiceText(error) : S.InvalidReply;
                return false;
            }
            var previous = State;
            var state = reply.State;
            state.Config.Validate();
            if (!Enum.IsDefined(state.Decision.EffectiveMode)) throw new JsonException();
            var (sensors, graphics) = await ReadSensors(state);
            if (Exiting) return false;
            if (sensors != null) recorded = UsageSample.From(sensors, state.Decision.EffectiveMode);
            // Background readings are only for the recorder. Hidden windows have nothing to refresh.
            var isShown = VisibleReadings;
            Graphics = isShown ? graphics : new();
            State = state with { Sensors = isShown ? sensors : null };
            _error = null;
            var initial = _first;
            _first = false;
            Online = true;
            if (initial || !previous.Config.Rules.SequenceEqual(state.Config.Rules) ||
                previous.Config.Behavior.StartWithWindows != state.Config.Behavior.StartWithWindows || _prefError != null)
            {
                try { _prefs.Sync(state.Config); _prefError = null; }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                    _prefError = ex.Message == S.StartupConflict ? S.StartupConflict : S.PrefsError;
                }
            }
            EnsureHotkey();
            if (!_preview && Environment.TickCount64 >= _checkConflict)
            {
                _checkConflict = Environment.TickCount64 + 60_000;
                _conflict = UserPreferences.CheckUxtu();
            }
            if (!initial && (previous.Decision.EffectiveMode != state.Decision.EffectiveMode || request.Operation == "next")
                && state.Config.Behavior.Notifications && state.Warning == null)
            {
                _toast?.Close();
                _toast = new ToastWindow(State, _flyout.IsVisible ? _flyout.ActualHeight - 8 : 0);
                _toast.Closed += (_, _) => _toast = null;
                _toast.Show();
            }
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException
            or JsonException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            Online = false;
            Graphics = new();
            _error = _preview ? S.PreviewOffline : S.Reconnecting;
            State = State with { Sensors = null };
            return false;
        }
        finally
        {
            Usage?.Record(now.ToUnixTimeSeconds(), recorded);
            _serial.Release();
            if (!Exiting)
            {
                UpdateIcon();
                if (_flyout.IsVisible) _flyout.Refresh();
                _settings?.Refresh();
            }
        }
    }

    private async Task<Reply> Exchange(Request request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        await using var pipe = new NamedPipeClientStream(".", _preview ? Protocol.PreviewPipe : Protocol.ServicePipe,
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        try { await pipe.ConnectAsync(_first ? 350 : 1500, token); }
        catch (TimeoutException) when (_preview && Environment.TickCount64 >= _retryAfter)
        {
            _retryAfter = Environment.TickCount64 + 15_000;
            var service = FindPreview();
            if (service == null) throw;
            using var process = Process.Start(new ProcessStartInfo(service, "--dry-run")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(service)!
            });
            await pipe.ConnectAsync(3500, token);
        }
        if (!_preview && !UserPreferences.TrustedPipe(pipe)) throw new UnauthorizedAccessException();
        var json = JsonSerializer.Serialize(request, Protocol.Json);
        if (Encoding.UTF8.GetByteCount(json) >= Protocol.MaxRequest) return new(Error: Locale.Neutral(nameof(S.ProfilesTooLarge)));
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), token);
        using var reader = new StreamReader(pipe);
        var response = await reader.ReadLineAsync(token);
        return JsonSerializer.Deserialize<Reply>(response ?? "", Protocol.Json) ?? throw new JsonException();
    }

    private static string? FindPreview()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        var build = root.Parent?.Name;
        return new[]
        {
            Path.Combine(root.FullName, "../Service/PowerModes.Service.exe"),
            Path.Combine(root.FullName, $"../../../../PowerModes.Service/bin/{build}/net10.0-windows/PowerModes.Service.exe")
        }.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    private void UpdateIcon()
    {
        if (_icon == null) return;
        var mode = ModeView.For(State.Decision.EffectiveMode);
        if (_iconMode != mode.Id)
        {
            var old = _icon.Icon;
            _icon.Icon = TrayArt.Icon(mode);
            _iconMode = mode.Id;
            old?.Dispose();
        }
        var text = Online ? $"{TrayTitle} · {mode.Name}\n{ModeView.Limits(State.Config.Modes[mode.Id])}" : $"{TrayTitle} · {S.Offline}";
        _icon.Text = text + (_preview ? "\n" + S.Simulation : "");
    }

    private nint OnMessage(nint hwnd, int msg, nint id, nint param, ref bool handled)
    {
        if (msg == 0x312 && id == 1 && !_capturing && Online)
        {
            handled = true;
            _ = Send(new("next"));
        }
        return 0;
    }

    public void SetCapture(bool capture)
    {
        _capturing = capture;
        EnsureHotkey();
    }

    private void EnsureHotkey()
    {
        if (_messages == null) return;
        var key = State.Config.Behavior.Binding;
        if (_registered == key && !_capturing) return;
        if (_registered != null) UnregisterHotKey(_messages.Handle, 1);
        _registered = !_capturing && RegisterHotKey(_messages.Handle, 1, key.Modifiers | 0x4000, key.Key) ? key : null;
    }

    public bool CanRegister(Hotkey key)
    {
        if (_registered == key) return true;
        if (_messages == null || !RegisterHotKey(_messages.Handle, 2, key.Modifiers | 0x4000, key.Key)) return false;
        UnregisterHotKey(_messages.Handle, 2);
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        _poll.Stop();
        Usage?.Save();
        _listen?.Unregister(null);
        _wake?.Dispose();
        if (_messages != null)
        {
            UnregisterHotKey(_messages.Handle, 1);
            _messages.Dispose();
            _messages = null;
        }
        if (_icon != null)
        {
            var icon = _icon.Icon;
            _icon.Visible = false;
            _icon.Dispose();
            icon?.Dispose();
        }
        base.OnExit(e);
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint handle, int id, int modifiers, int key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint handle, int id);
}
