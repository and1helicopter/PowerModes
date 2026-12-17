using System.Management;
using System.Text.Json;
using Microsoft.Win32;
using PowerModes.Core;

namespace PowerModes.Service;

internal enum GraphicsMode : uint { Hybrid = 0, Integrated = 1, Auto = 2 }

internal interface IGraphicsHardware
{
    (bool Radeon, bool Rtx) Adapters();
    GraphicsMode? ReadMode();
    void SetMode(GraphicsMode mode);
    void NotifyPresence(bool present);
}

// A graphics transition takes several seconds. Poll on service ticks without blocking profile changes.
internal sealed class GamingGraphics(IGraphicsHardware hardware, string restorePath)
{
    private const string Failed = "RTX 4060 недоступна. Проверьте режим Hybrid в Lenovo Legion Toolkit.";
    private const string IdleFailed = "Не удалось отключить RTX 4060. Проверьте Hybrid и режим Optimus для экрана.";
    private const string RestoreFailed = "Не удалось восстановить режим графики Lenovo.";
    private (PowerMode Mode, int Resume, bool Battery)? _target;
    private long _started;
    private long _nextCheck;
    private long _nextWrite;
    private long _nextNotify;
    private int _notifications;
    private bool _detached;
    private string? _warning;

    public string? Update(PowerMode mode, int resume, bool battery, long now)
    {
        var idle = mode == PowerMode.Idle;
        var gaming = mode is PowerMode.Game or PowerMode.Max;
        var target = (mode, resume, battery);
        if (_target != target)
        {
            _target = target;
            _detached = false;
            _started = _nextWrite = now;
            _notifications = idle ? 3 : 0;
            _nextNotify = now + 5000;
            _warning = null;
        }
        else if (now < _nextCheck) return _warning;

        _nextCheck = now + 10000;
        var failure = idle ? IdleFailed : gaming ? Failed : RestoreFailed;
        try
        {
            var restoring = File.Exists(restorePath);
            if (!idle && !gaming && !restoring) return _warning = null;

            var (radeon, rtx) = hardware.Adapters();
            if (idle && !radeon) return _warning = IdleFailed;
            if (_detached && rtx)
            {
                _detached = false;
                _started = _nextWrite = now;
                _notifications = 3;
                _nextNotify = now + 5000;
            }
            var current = hardware.ReadMode();
            if (current == null) return _warning = gaming && rtx && !restoring ? null : failure;

            var desired = idle ? GraphicsMode.Integrated :
                gaming ? GraphicsMode.Hybrid : ReadBackup();
            if (gaming && !restoring && current == GraphicsMode.Auto && rtx)
                return _warning = null;

            if (current != desired && now >= _nextWrite)
            {
                // Preserve the owner's Hybrid/Auto choice across service restarts.
                if (idle && !restoring) Storage.Save(restorePath, current.Value);
                _nextWrite = now + 30000;
                hardware.SetMode(desired);
                _notifications = idle ? 3 : 1;
                _nextNotify = now + 5000;
                _started = now;
                _nextCheck = now + 1000;
                return _warning;
            }

            var confirmed = current == desired;
            var ready = confirmed && (idle ? !rtx : !gaming || rtx);
            if (confirmed && _notifications > 0 && (now >= _nextNotify || !idle && rtx))
            {
                _notifications = ready ? 0 : _notifications - 1;
                _nextNotify = now + 5000;
                hardware.NotifyPresence(rtx);
            }
            if (ready)
            {
                _detached = idle;
                if (!idle)
                {
                    if (_notifications > 0) _nextCheck = _nextNotify;
                    else
                    {
                        if (restoring) File.Delete(restorePath);
                        _nextCheck = long.MaxValue;
                    }
                }
                else _notifications = 0;
                return _warning = null;
            }
            if (now - _started < 15000)
            {
                _nextCheck = now + 1000;
                return _warning;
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
    public (bool Radeon, bool Rtx) Adapters()
    {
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
                rtx |= id.StartsWith(@"PCI\VEN_10DE&DEV_28E0&", StringComparison.OrdinalIgnoreCase);
            }
        }
        return (radeon, rtx);
    }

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
