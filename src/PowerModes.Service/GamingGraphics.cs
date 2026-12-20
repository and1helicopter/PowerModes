using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using PowerModes.Core;

namespace PowerModes.Service;

internal enum GraphicsMode : uint { Hybrid = 0, Integrated = 1, Auto = 2 }
internal enum EjectResult { WaitingForSleep, Unavailable, Rejected, Requested }

internal interface IGraphicsHardware
{
    (bool Radeon, bool Rtx) Adapters();
    GraphicsMode? ReadMode();
    void SetMode(GraphicsMode mode);
    void NotifyPresence(bool present);
    EjectResult TryEjectSleepingRtx();
}

// A graphics transition takes several seconds. Poll on service ticks without blocking profile changes.
internal sealed class GamingGraphics(IGraphicsHardware hardware, string restorePath)
{
    private const string Failed = "RTX 4060 недоступна. Проверьте режим Hybrid в Lenovo Legion Toolkit.";
    private const string IdleFailed = "Не удалось отключить RTX 4060. Проверьте Hybrid и режим Optimus для экрана.";
    private const string WaitingForSleep = "RTX 4060 ещё не перешла в сон. Отключение продолжится автоматически.";
    private const string EjectRejected = "Windows отклонила отключение RTX 4060. Служба повторит попытку.";
    private (PowerMode Mode, int Resume, bool Battery)? _target;
    private long _started;
    private long _nextCheck;
    private long _nextWrite;
    private long _nextNotify;
    private long _nextEject;
    private EjectResult? _eject;
    private int _notifications;
    private bool _detached;
    private string? _warning;

    public string? Update(PowerMode mode, int resume, bool battery, long now)
    {
        var integrated = mode is PowerMode.Idle or PowerMode.Light or PowerMode.Medium;
        var gaming = !integrated;
        var target = (mode, resume, battery);
        if (_target != target)
        {
            _target = target;
            _detached = false;
            _started = _nextWrite = now;
            _nextEject = now + 5000;
            _eject = null;
            _notifications = integrated ? 3 : 0;
            _nextNotify = now + 5000;
            _warning = null;
        }
        else if (now < _nextCheck) return _warning;

        _nextCheck = now + 10000;
        var failure = integrated ? IdleFailed : Failed;
        try
        {
            var restoring = File.Exists(restorePath);

            var (radeon, rtx) = hardware.Adapters();
            if (integrated && !radeon) return _warning = IdleFailed;
            if (_detached && rtx)
            {
                _detached = false;
                _started = _nextWrite = now;
                _nextEject = now + 5000;
                _eject = null;
                _notifications = 3;
                _nextNotify = now + 5000;
            }
            var current = hardware.ReadMode();
            if (current == null) return _warning = gaming && rtx && !restoring ? null : failure;

            var desired = integrated ? GraphicsMode.Integrated : GraphicsMode.Hybrid;
            if (gaming && !restoring && current == GraphicsMode.Auto && rtx)
                return _warning = null;

            if (current != desired && now >= _nextWrite)
            {
                // Preserve the owner's Hybrid/Auto choice across service restarts.
                if (integrated && !restoring) Storage.Save(restorePath, current.Value);
                _nextWrite = now + 30000;
                hardware.SetMode(desired);
                _nextEject = now + 5000;
                _eject = null;
                _notifications = integrated ? 3 : 1;
                _nextNotify = now + 5000;
                _started = now;
                _nextCheck = now + 1000;
                return _warning;
            }

            var confirmed = current == desired;
            if (confirmed && integrated && rtx && now >= _nextEject)
            {
                _eject = hardware.TryEjectSleepingRtx();
                // A D0 sample is not an eject request. Catch D3 promptly after a game exits.
                _nextEject = now + (_eject == EjectResult.WaitingForSleep ? 2000 : 30000);
                if (_eject == EjectResult.Requested)
                {
                    // Only report detachment after PnP confirms the transition.
                    _nextCheck = now + 1000;
                    _nextNotify = _nextCheck;
                    _notifications = 1;
                    return _warning;
                }
            }
            var ready = confirmed && (integrated ? !rtx : rtx);
            if (confirmed && _notifications > 0 && (now >= _nextNotify || !integrated && rtx))
            {
                _notifications = ready ? 0 : _notifications - 1;
                _nextNotify = now + 5000;
                hardware.NotifyPresence(rtx);
            }
            if (ready)
            {
                _detached = integrated;
                _notifications = 0;
                if (gaming)
                {
                    if (restoring) File.Delete(restorePath);
                    _nextCheck = long.MaxValue;
                }
                return _warning = null;
            }
            if (now - _started < 15000)
            {
                _nextCheck = now + 1000;
                return _warning;
            }
            if (integrated && confirmed && rtx)
            {
                if (_eject == EjectResult.WaitingForSleep)
                {
                    _nextCheck = _nextEject;
                    return _warning = WaitingForSleep;
                }
                if (_eject == EjectResult.Rejected) return _warning = EjectRejected;
            }
            return _warning = failure;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return _warning = failure;
        }
    }

    public void ReleaseIdle()
    {
        if (!File.Exists(restorePath)) return;
        try
        {
            var previous = ReadBackup();
            if (hardware.ReadMode() == GraphicsMode.Integrated) hardware.SetMode(previous);
            if (hardware.ReadMode() == previous) File.Delete(restorePath);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private GraphicsMode ReadBackup() =>
        JsonSerializer.Deserialize<GraphicsMode>(File.ReadAllText(restorePath), Protocol.Json) switch
        {
            GraphicsMode.Hybrid => GraphicsMode.Hybrid,
            GraphicsMode.Auto => GraphicsMode.Auto,
            _ => throw new JsonException()
        };
}

internal sealed class LegionGraphics : IGraphicsHardware
{
    private string? _rtxId;

    public (bool Radeon, bool Rtx) Adapters()
    {
        _rtxId = null;
        using var query = new ManagementObjectSearcher(
            "SELECT PNPDeviceID,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass='Display'");
        using var devices = query.Get();
        bool radeon = false, rtx = false;
        foreach (ManagementObject device in devices)
        {
            using (device)
            {
                if (device["PNPDeviceID"] is not string id || device["ConfigManagerErrorCode"] is not 0u) continue;
                radeon |= id.StartsWith(@"PCI\VEN_1002&", StringComparison.OrdinalIgnoreCase);
                if (id.StartsWith(@"PCI\VEN_10DE&DEV_28E0&SUBSYS_3C9317AA&", StringComparison.OrdinalIgnoreCase))
                    _rtxId = id;
                rtx |= id.StartsWith(@"PCI\VEN_10DE&DEV_28E0&", StringComparison.OrdinalIgnoreCase);
            }
        }
        return (radeon, rtx);
    }

    public EjectResult TryEjectSleepingRtx()
    {
        if (_rtxId == null || CM_Locate_DevNodeW(out var node, _rtxId, 0) != 0) return EjectResult.Unavailable;
        byte[] data = new byte[4];
        uint size = 4;
        if (CM_Get_DevNode_Registry_PropertyW(node, 0x10, out _, data, ref size, 0) != 0 ||
            size != 4 || (BitConverter.ToUInt32(data) & 6) != 6) return EjectResult.Unavailable; // ejectable and removable
        var power = ReadPowerState(node);
        if (power != 4) return power is 1 or 2 or 3 ? EjectResult.WaitingForSleep : EjectResult.Unavailable;
        // Windows can veto removal. Never disable the device or terminate a process.
        return CM_Request_Device_EjectW(node, out _, new StringBuilder(512), 512, 0) == 0
            ? EjectResult.Requested : EjectResult.Rejected;
    }

    // Reads the power state Windows last recorded. Does not query or wake the GPU.
    public bool IsRtxAwake() => _rtxId != null && CM_Locate_DevNodeW(out var node, _rtxId, 0) == 0 && ReadPowerState(node) == 1;

    // Returns the device power state, 1 for D0 to 4 for D3, or null when Windows does not report it.
    private static uint? ReadPowerState(uint node)
    {
        var data = new byte[56];
        var size = (uint)data.Length;
        return CM_Get_DevNode_Registry_PropertyW(node, 0x1F, out _, data, ref size, 0) == 0 && size >= 8
            ? BitConverter.ToUInt32(data, 4) : null; // CM_POWER_DATA.PD_MostRecentPowerState
    }

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
        [Out] byte[] buffer, ref uint size, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Request_Device_EjectW(uint node, out uint veto, StringBuilder name, uint length, uint flags);

    public GraphicsMode? ReadMode()
    {
        // Never change the MUX, BIOS graphics device or a dedicated-only configuration.
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (bios?.GetValue("SystemManufacturer") is not "LENOVO" || bios.GetValue("SystemProductName") is not "82XT")
            return null;
        using var zone = OpenZone();
        if (Invoke(zone, "IsSupportIGPUMode") == 0 ||
            (Invoke(zone, "IsSupportGSync") != 0 && Invoke(zone, "GetGSyncStatus") != 0)) return null;
        var mode = (GraphicsMode)Invoke(zone, "GetIGPUModeStatus");
        return Enum.IsDefined(mode) ? mode : null;
    }

    public void SetMode(GraphicsMode mode)
    {
        using var zone = OpenZone();
        Invoke(zone, "SetIGPUModeStatus", "mode", (uint)mode);
    }

    public void NotifyPresence(bool present)
    {
        using var zone = OpenZone();
        Invoke(zone, "NotifyDGPUStatus", "Status", present ? 1u : 0u);
    }

    private static ManagementObject OpenZone()
    {
        using var query = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_GAMEZONE_DATA");
        using var zones = query.Get();
        return zones.Cast<ManagementObject>().First();
    }

    private static uint Invoke(ManagementObject zone, string method, string? parameter = null, uint value = 0)
    {
        using var input = zone.GetMethodParameters(method);
        if (parameter != null) input[parameter] = value;
        using var output = zone.InvokeMethod(method, input, null);
        // Setters have no required Data output.
        return parameter == null ? Convert.ToUInt32(output["Data"] ?? throw new InvalidDataException()) : 0;
    }
}
