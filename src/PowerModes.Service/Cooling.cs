using System.Diagnostics;
using System.Text.Json;
using PowerModes.Core;

namespace PowerModes.Service;

internal interface IFanHardware
{
    FanSupport ReadSupport();
    uint ReadLiveMode();
    // Waits 100 ms and notifies the NVIDIA device. Never poll it.
    uint ReadSavedMode();
    void SetMode(uint mode);
    uint ReadFeature(uint id);
    void WriteFeature(uint id, uint value);
    int[] ReadCurve();
    void WriteCurve(IReadOnlyList<int> levels);
    bool IsRtxPresent();
    bool IsRtxAwake();
}

internal enum CoolingState { Idle, Controlled, Yielded, Failed, RestorePending }

internal sealed record FanBackup(uint Mode, bool FullSpeed);

// Selected marks an accepted setMode or next request, even for the mode that is already active.
internal sealed record CoolingRequest(PowerMode Mode, ModeSettings Settings, bool OnBattery, int Resume,
    bool Enabled = true, bool Selected = false, bool NewBoot = false)
{
    public bool WantsControl => Settings.Fan != FanMode.Auto || Settings.GpuTemperatureLimitC != 0;
    public bool NeedsControl => Enabled && !OnBattery && WantsControl;

    // A mode change on the tick where the power source changed counts as caused by the power source.
    public bool IsUserChoiceAfter(CoolingRequest previous) => Selected || NewBoot
        || (Mode == previous.Mode ? !Settings.HasSameCooling(previous.Settings) : OnBattery == previous.OnBattery);

    public bool HasMovedSince(CoolingRequest previous) => NewBoot || Mode != previous.Mode
        || OnBattery != previous.OnBattery || Resume != previous.Resume;
}

// Holds Lenovo Custom mode while a profile needs it. The firmware runs the curve and the RTX limit;
// nothing here reacts to temperature.
internal sealed class Cooling(IFanHardware hardware, string restorePath, Action<int>? sleep = null)
{
    private const string Unsupported = "Управление вентиляторами не поддерживается на этой модели или версии BIOS.";
    private const string ApplyFailed = "Не удалось применить настройки вентиляторов. Управление возвращено Lenovo.";
    private const string AdapterRefused = "Lenovo не включила пользовательский режим. Проверьте, что подключён штатный адаптер питания.";
    private const string RestoreFailed = "Не удалось вернуть прежний режим Lenovo. Переключите режим клавишами Fn+Q.";
    private const string YieldedNotice = "Действует режим Lenovo, выбранный по Fn+Q. Чтобы вернуть свои вентиляторы, выберите режим PowerModes ещё раз.";

    private const int CheckInterval = 10_000;
    private const int MissingRtxInterval = 2_000;
    private const int RetryDelay = 30_000;
    private const int TroubleWindow = 60_000;
    private const int MaxTroubles = 3;
    private const int MaxRestoreRetries = 3;
    private const int CustomWaitStep = 100;
    private const int CustomWaitSteps = 10;
    private const int MaxRpm = 10_000;
    private const int MaxTemperature = 120;

    private readonly Action<int> _sleep = sleep ?? Thread.Sleep;
    private readonly List<long> _troubles = []; // times of recent failures and corrections
    private CoolingRequest? _request;
    private GpuPower? _gpuPower;
    private bool _unsupported;
    private bool _rtxPresent;
    private bool _customConfirmed; // once Custom was live, any other saved mode is somebody's choice
    private bool? _limitWritten; // null when unknown, as after a crash or an interrupted write
    private bool _yielding;
    private int _failedAttempts;
    private int _restoreRetries;
    private long _retryAt;
    private long _nextCheck;
    private long _nextRtxCheck;
    private long _nextRestore;
    private (CoolingState State, string? Warning) _afterRestore;

    public CoolingState State { get; private set; }
    public string? Warning { get; private set; }

    // Information, not an error. Shown only where the curve or limit would otherwise be active.
    public string? Notice => State == CoolingState.Yielded && _request?.NeedsControl == true ? YieldedNotice : null;

    // Lenovo modes bring their own CPU limits, so the caller must apply the UXTU plan again.
    public bool ModeWritten { get; private set; }

    public void Update(CoolingRequest request, long now)
    {
        ModeWritten = false;
        var previous = _request ?? request;
        _request = request;
        var moved = request.HasMovedSince(previous);
        var userChose = request.IsUserChoiceAfter(previous);
        if (moved || !request.Settings.HasSameCooling(previous.Settings))
        {
            ForgetTroubles();
            _retryAt = now;
        }

        if (_unsupported)
        {
            Warning = request.NeedsControl || File.Exists(restorePath) ? Unsupported : null;
            return;
        }
        if (State == CoolingState.Yielded && userChose) State = CoolingState.Idle;
        if (State == CoolingState.RestorePending) ContinueRestore(moved || request.Selected, userChose, now);
        if (State == CoolingState.Failed && now >= _retryAt) State = CoolingState.Idle;
        if (State is CoolingState.Yielded or CoolingState.Failed or CoolingState.RestorePending) return;

        if (!request.NeedsControl)
        {
            Release(CoolingState.Idle, null, now, userChose);
            return;
        }
        if (State == CoolingState.Idle) Enter(now);
        else Maintain(request, previous, userChose, now);
    }

    // Called once when the service stops.
    public void ReleaseOnStop() => TryRestore(null);

    public Telemetry AddReadings(Telemetry sensors, PowerMode mode) => sensors with
    {
        Fan1Rpm = Plausible(sensors.Fan1Rpm, 0, MaxRpm) ?? Read(LenovoFirmware.Fan1Rpm, 0, MaxRpm),
        Fan2Rpm = Plausible(sensors.Fan2Rpm, 0, MaxRpm) ?? Read(LenovoFirmware.Fan2Rpm, 0, MaxRpm),
        GpuTemperatureC = sensors.GpuTemperatureC ?? (mode.UsesRtx() && hardware.IsRtxAwake()
            ? Read(LenovoFirmware.GpuTemperature, 1, MaxTemperature) : null)
    };

    private int? Read(uint id, int minimum, int maximum)
    {
        try { return Plausible(hardware.ReadFeature(id), minimum, maximum); }
        catch (Exception ex)
        {
            // An unknown reading is shown as a dash.
            Debug.WriteLine(ex);
            return null;
        }
    }

    private static int? Plausible(long? value, int minimum, int maximum) =>
        value >= minimum && value <= maximum ? (int)value : null;

    private void Enter(long now)
    {
        _customConfirmed = false;
        try
        {
            if (!EnsureSupported())
            {
                State = CoolingState.Idle;
                return;
            }
            SaveBackup();
            if (hardware.ReadLiveMode() != LenovoFirmware.Custom && !SwitchToCustom())
            {
                var saved = hardware.ReadSavedMode();
                if (saved == LenovoFirmware.Custom) RefuseControl(now, saved);
                else Fail(now, saved);
                return;
            }
            _customConfirmed = true;
            WriteAll(now);
            State = CoolingState.Controlled;
            Warning = null;
            _failedAttempts = 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Fail(now);
        }
    }

    private void Maintain(CoolingRequest request, CoolingRequest previous, bool userChose, long now)
    {
        try
        {
            var mustRewrite = request.Mode != previous.Mode || request.Resume != previous.Resume
                || !request.Settings.HasSameCooling(previous.Settings) || FindReappearedRtx(request, now);
            var isCheckDue = now >= _nextCheck;
            if (!mustRewrite && !isCheckDue && !userChose) return;
            // Until Custom is seen again, an Fn+Q press may be older than a PowerModes choice on this tick.
            if (userChose) _customConfirmed = false;
            if (hardware.ReadLiveMode() != LenovoFirmware.Custom)
            {
                // A PowerModes choice on this tick is newer than the Lenovo one.
                if (userChose) Enter(now);
                else LeaveCustom(now);
                return;
            }
            _customConfirmed = true;
            if (mustRewrite) WriteAll(now);
            else if (isCheckDue) CorrectDifferences(now);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Fail(now);
        }
    }

    private void LeaveCustom(long now)
    {
        var saved = hardware.ReadSavedMode();
        if (saved == LenovoFirmware.Custom) RefuseControl(now, saved);
        else Release(CoolingState.Idle, null, now, savedMode: saved);
    }

    private bool EnsureSupported()
    {
        if (_gpuPower != null) return true;
        _gpuPower = LenovoFirmware.CheckSupport(hardware.ReadSupport());
        _unsupported = _gpuPower == null;
        if (_unsupported) Warning = Unsupported;
        return !_unsupported;
    }

    private void SaveBackup()
    {
        var existing = File.Exists(restorePath) ? ReadBackup() : null;
        var saved = hardware.ReadSavedMode();
        var mode = saved switch
        {
            LenovoFirmware.Custom => existing?.Mode ?? LenovoFirmware.Custom,
            LenovoFirmware.Extreme => LenovoFirmware.Performance,
            LenovoFirmware.Quiet or LenovoFirmware.Balanced or LenovoFirmware.Performance => saved,
            _ => throw new InvalidDataException($"Unknown Lenovo mode {saved}.")
        };
        // With a backup in place the current full speed may be ours.
        var fullSpeed = existing?.FullSpeed ?? hardware.ReadFeature(LenovoFirmware.FullSpeed) != 0;
        if (existing == null) _limitWritten = false;
        // Custom mode is written next and survives a power loss, so its backup must survive one too.
        Storage.SaveDurably(restorePath, new FanBackup(mode, fullSpeed));
    }

    private FanBackup ReadBackup()
    {
        try
        {
            var backup = JsonSerializer.Deserialize<FanBackup>(File.ReadAllText(restorePath), Protocol.Json);
            if (backup?.Mode is LenovoFirmware.Quiet or LenovoFirmware.Balanced or LenovoFirmware.Performance or LenovoFirmware.Custom)
                return backup;
        }
        catch (JsonException ex) { Debug.WriteLine(ex); }
        return new(LenovoFirmware.Balanced, false);
    }

    private bool SwitchToCustom()
    {
        SetMode(LenovoFirmware.Custom);
        for (var step = 0; step < CustomWaitSteps; step++)
        {
            if (hardware.ReadLiveMode() == LenovoFirmware.Custom) return true;
            _sleep(CustomWaitStep);
        }
        return hardware.ReadLiveMode() == LenovoFirmware.Custom;
    }

    private void SetMode(uint mode)
    {
        ModeWritten = true;
        hardware.SetMode(mode);
    }

    private IReadOnlyList<int> TargetCurve =>
        _request!.Settings is { Fan: FanMode.Custom, FanCurve: { } curve } ? curve : FanCurve.Default;

    private List<(uint Id, uint Value)> TargetFeatures()
    {
        List<(uint, uint)> features = [];
        if (_rtxPresent)
        {
            var limit = _request!.Settings.GpuTemperatureLimitC;
            features.Add((LenovoFirmware.GpuConfigurableTgp, _gpuPower!.ConfigurableTgp));
            features.Add((LenovoFirmware.GpuBoost, _gpuPower.Boost));
            features.Add((LenovoFirmware.GpuTotalPower, _gpuPower.Total));
            features.Add((LenovoFirmware.GpuDynamicBoost, _gpuPower.DynamicBoost));
            features.Add((LenovoFirmware.GpuTemperatureLimit,
                limit == 0 ? LenovoFirmware.DefaultGpuTemperatureLimit : (uint)limit));
        }
        features.Add((LenovoFirmware.FullSpeed, _request!.Settings.Fan == FanMode.Maximum ? 1u : 0u));
        return features;
    }

    // A matching readback does not prove that the NVIDIA driver still has the limit, so resume and
    // a returning RTX rewrite everything as well.
    private void WriteAll(long now)
    {
        _rtxPresent = _request!.Mode.UsesRtx() && hardware.IsRtxPresent();
        ScheduleRtxCheck(now);
        Write(TargetFeatures(), true);
        _nextCheck = now + CheckInterval;
    }

    private void CorrectDifferences(long now)
    {
        _nextCheck = now + CheckInterval;
        var features = TargetFeatures().Where(feature => hardware.ReadFeature(feature.Id) != feature.Value).ToList();
        var isCurveWrong = !hardware.ReadCurve().SequenceEqual(TargetCurve);
        if (features.Count == 0 && !isCurveWrong) return;
        if (RecentTroubles(now) >= MaxTroubles)
        {
            Fail(now);
            return;
        }
        _troubles.Add(now);
        Write(features, isCurveWrong);
    }

    private void Write(List<(uint Id, uint Value)> features, bool writeCurve)
    {
        foreach (var (id, value) in features)
        {
            if (id == LenovoFirmware.GpuTemperatureLimit) _limitWritten = null;
            hardware.WriteFeature(id, value);
            if (id == LenovoFirmware.GpuTemperatureLimit) _limitWritten = true;
        }
        if (writeCurve) hardware.WriteCurve(TargetCurve);
        foreach (var (id, value) in features) VerifyFeature(id, value);
        if (writeCurve && !hardware.ReadCurve().SequenceEqual(TargetCurve))
            throw new InvalidDataException("Fan curve readback differs.");
    }

    private void VerifyFeature(uint id, uint expected)
    {
        var actual = hardware.ReadFeature(id);
        if (actual != expected) throw new InvalidDataException($"Feature 0x{id:X8} is {actual}, expected {expected}.");
    }

    private bool FindReappearedRtx(CoolingRequest request, long now)
    {
        if (!request.Mode.UsesRtx() || now < _nextRtxCheck) return false;
        var wasPresent = _rtxPresent;
        _rtxPresent = hardware.IsRtxPresent();
        ScheduleRtxCheck(now);
        return _rtxPresent && !wasPresent;
    }

    private void ScheduleRtxCheck(long now) => _nextRtxCheck = now + (_rtxPresent ? CheckInterval : MissingRtxInterval);

    private int RecentTroubles(long now) => _troubles.Count(time => now - time <= TroubleWindow);

    private void ForgetTroubles()
    {
        _troubles.Clear();
        _failedAttempts = 0;
    }

    private void Fail(long now, uint? savedMode = null)
    {
        _troubles.RemoveAll(time => now - time > TroubleWindow);
        _troubles.Add(now);
        _failedAttempts++;
        var isExhausted = _troubles.Count >= MaxTroubles || _failedAttempts >= MaxTroubles;
        _retryAt = isExhausted ? long.MaxValue : now + RetryDelay;
        Release(CoolingState.Failed, ApplyFailed, now, savedMode: savedMode);
    }

    // The firmware keeps the request but does not run Custom, usually because of a weak adapter.
    private void RefuseControl(long now, uint savedMode)
    {
        _retryAt = long.MaxValue;
        Release(CoolingState.Failed, AdapterRefused, now, savedMode: savedMode);
    }

    private void Release(CoolingState next, string? warning, long now, bool userChose = false, uint? savedMode = null)
    {
        _afterRestore = (next, warning);
        if (userChose) _customConfirmed = false;
        _restoreRetries = 0;
        Restore(now, savedMode);
    }

    private void ContinueRestore(bool restart, bool userChose, long now)
    {
        var endsYield = _yielding && userChose;
        if (endsYield) _afterRestore = (CoolingState.Idle, null);
        // The choice wins over an Fn+Q press that the failed reads have hidden so far.
        if (userChose) _yielding = _customConfirmed = false;
        if (restart || endsYield) _restoreRetries = 0;
        else if (now < _nextRestore || _restoreRetries >= MaxRestoreRetries) return;
        else _restoreRetries++;
        Restore(now, null);
    }

    private void Restore(long now, uint? savedMode)
    {
        if (!TryRestore(savedMode))
        {
            State = CoolingState.RestorePending;
            Warning = RestoreFailed;
            _nextRestore = now + CheckInterval;
            return;
        }
        (State, Warning) = _unsupported ? (CoolingState.Idle, Unsupported)
            : _yielding ? (CoolingState.Yielded, null) : _afterRestore;
        if (_yielding) ForgetTroubles();
        _yielding = _customConfirmed = false;
    }

    // Every step is attempted even when another one fails. Finished steps become no-ops on the next try.
    private bool TryRestore(uint? savedMode)
    {
        if (!File.Exists(restorePath)) return true;
        var canWrite = false;
        if (!Attempt(() => canWrite = EnsureSupported())) return false;
        if (!canWrite) return true;
        FanBackup? backup = null;
        if (!Attempt(() => backup = ReadBackup())) return false;
        var isLimitDone = Attempt(RestoreLimit);
        var isSpeedDone = Attempt(() => RestoreFullSpeed(backup!));
        var isModeDone = _yielding || Attempt(() => RestoreMode(backup!, savedMode));
        return isLimitDone && isSpeedDone && isModeDone && Attempt(() => File.Delete(restorePath));
    }

    private static bool Attempt(Action step)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception ex)
        {
            // The caller keeps the backup, warns and retries.
            Debug.WriteLine(ex);
            return false;
        }
    }

    private void RestoreLimit()
    {
        if (_limitWritten == false || !hardware.IsRtxPresent()) return;
        if (_limitWritten == true
            || hardware.ReadFeature(LenovoFirmware.GpuTemperatureLimit) != LenovoFirmware.DefaultGpuTemperatureLimit)
            hardware.WriteFeature(LenovoFirmware.GpuTemperatureLimit, LenovoFirmware.DefaultGpuTemperatureLimit);
        _limitWritten = false;
    }

    private void RestoreFullSpeed(FanBackup backup)
    {
        var fullSpeed = backup.FullSpeed ? 1u : 0u;
        if (hardware.ReadFeature(LenovoFirmware.FullSpeed) == fullSpeed) return;
        hardware.WriteFeature(LenovoFirmware.FullSpeed, fullSpeed);
        VerifyFeature(LenovoFirmware.FullSpeed, fullSpeed);
    }

    private void RestoreMode(FanBackup backup, uint? savedMode)
    {
        if ((savedMode ?? hardware.ReadSavedMode()) != LenovoFirmware.Custom)
        {
            // The user already chose another mode. Leave it alone.
            _yielding = _customConfirmed;
            return;
        }
        if (backup.Mode == LenovoFirmware.Custom)
        {
            // The owner was in Custom before PowerModes. Leave it there with firmware defaults.
            hardware.WriteCurve(FanCurve.Default);
            if (hardware.IsRtxPresent())
                hardware.WriteFeature(LenovoFirmware.GpuTemperatureLimit, LenovoFirmware.DefaultGpuTemperatureLimit);
            return;
        }
        _customConfirmed = false; // from here on a saved mode other than Custom is our own
        SetMode(backup.Mode);
        // On battery the live mode reads Balanced, so confirm through the saved request.
        if (hardware.ReadSavedMode() != backup.Mode) throw new InvalidDataException("Lenovo mode was not restored.");
    }
}

// Fans of the preview and of tests. Never opens root\WMI.
internal sealed class SimulatedFans : IFanHardware
{
    private readonly Dictionary<uint, uint> _features = new() { [LenovoFirmware.FullSpeed] = 0 };
    private int[] _curve = [.. FanCurve.Default];
    private uint _mode = LenovoFirmware.Performance;
    private uint _modeBeforeCustom = LenovoFirmware.Performance;
    private int? _fnQ;

    // A higher counter than last time simulates Fn+Q, which leaves Custom for the mode before it.
    public void PressFnQ(int counter)
    {
        if (counter > _fnQ && _mode == LenovoFirmware.Custom) _mode = _modeBeforeCustom;
        _fnQ = counter;
    }

    public FanSupport ReadSupport()
    {
        const uint writable = 7;
        static FirmwareCapability[] Limits(uint id, uint standard, uint minimum, uint maximum) =>
            [new(id | 0x0300, 1, standard, minimum, maximum), new(id | 0xFF00, writable, standard, minimum, maximum)];
        return new("LENOVO", "82XT", "LYCN50WW", 6, [[.. FanCurve.Rpm]],
        [
            new(LenovoFirmware.FullSpeed, writable, 0, 0, 0),
            .. Limits(LenovoFirmware.GpuConfigurableTgp, 90, 60, 115),
            .. Limits(LenovoFirmware.GpuBoost, 25, 0, 25),
            .. Limits(LenovoFirmware.GpuTotalPower, 45, 10, 50),
            .. Limits(LenovoFirmware.GpuDynamicBoost, 0, 0, 20),
            .. Limits(LenovoFirmware.GpuTemperatureLimit, 87, 75, 87)
        ]);
    }

    public uint ReadLiveMode() => _mode;

    public uint ReadSavedMode() => _mode;

    public void SetMode(uint mode)
    {
        if (_mode != LenovoFirmware.Custom) _modeBeforeCustom = _mode;
        _mode = mode;
        Console.WriteLine($"SIMULATED FAN mode={mode}");
    }

    // RPM and temperature come from dry-run-state.json. Anything not written yet reads as implausible.
    public uint ReadFeature(uint id) => _features.GetValueOrDefault(id, uint.MaxValue);

    public void WriteFeature(uint id, uint value)
    {
        _features[id] = value;
        Console.WriteLine($"SIMULATED FAN {Describe(id)}={value}");
    }

    public int[] ReadCurve() => _curve;

    public void WriteCurve(IReadOnlyList<int> levels)
    {
        LenovoFirmware.BuildCurvePayload(levels);
        _curve = [.. levels];
        Console.WriteLine($"SIMULATED FAN curve={string.Join(',', levels)}");
    }

    public bool IsRtxPresent() => true;

    public bool IsRtxAwake() => false;

    private static string Describe(uint id) => id switch
    {
        LenovoFirmware.GpuConfigurableTgp => "gpuTgpWatts",
        LenovoFirmware.GpuBoost => "gpuBoostWatts",
        LenovoFirmware.GpuTotalPower => "gpuTotalWatts",
        LenovoFirmware.GpuDynamicBoost => "gpuDynamicBoostWatts",
        LenovoFirmware.GpuTemperatureLimit => "rtxLimitC",
        LenovoFirmware.FullSpeed => "fullSpeed",
        _ => $"0x{id:X8}"
    };
}
