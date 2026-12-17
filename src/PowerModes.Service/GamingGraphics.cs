using System.Management;
using Microsoft.Win32;
using PowerModes.Core;

namespace PowerModes.Service;

internal interface IGraphicsHardware
{
    bool IsReady();
    bool RequestHybrid();
    void NotifyPresence(bool present);
}

// A graphics transition takes several seconds. Poll on service ticks without blocking profile changes.
internal sealed class GamingGraphics(IGraphicsHardware hardware)
{
    private const string Failed = "RTX 4060 недоступна. Проверьте режим Hybrid в Lenovo Legion Toolkit.";
    private (PowerMode Mode, int Resume, bool Battery)? _target;
    private long _started;
    private long _nextCheck;
    private bool _notify;
    private string? _warning;

    public string? Update(PowerMode mode, int resume, bool battery, long now)
    {
        if (mode is not (PowerMode.Game or PowerMode.Max))
        {
            _target = null;
            _notify = false;
            return _warning = null;
        }

        var target = (mode, resume, battery);
        var entering = _target != target;
        if (!entering && now < _nextCheck) return _warning;
        _target = target;
        try
        {
            var ready = hardware.IsReady();
            if (entering)
            {
                _started = now;
                _warning = null;
                if (!ready && !_notify) _notify = hardware.RequestHybrid();
            }
            if (_notify && (ready || now - _started >= 5000))
            {
                _notify = false;
                hardware.NotifyPresence(ready);
            }
            _nextCheck = ready ? long.MaxValue : now + (now - _started >= 15000 ? 10000 : 1000);
            _warning = ready ? null : now - _started >= 15000 ? Failed : _warning;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            _nextCheck = now + 10000;
            _warning = Failed;
        }
        return _warning;
    }
}

internal sealed class LegionGraphics : IGraphicsHardware
{
    public bool IsReady()
    {
        using var query = new ManagementObjectSearcher(
            "SELECT PNPDeviceID,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass='Display'");
        using var devices = query.Get();
        foreach (ManagementObject device in devices)
        {
            using (device)
                if (device["PNPDeviceID"] is string id && id.StartsWith(@"PCI\VEN_10DE&DEV_28E0&", StringComparison.OrdinalIgnoreCase)
                    && device["ConfigManagerErrorCode"] is 0u) return true;
        }
        return false;
    }

    public bool RequestHybrid()
    {
        // 82XT GameZone states: 0 = Hybrid, 1 = iGPU only, 2 = Hybrid Auto.
        // Never change the MUX, BIOS graphics device or a dedicated-only configuration.
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        if (bios?.GetValue("SystemManufacturer") is not "LENOVO" || bios.GetValue("SystemProductName") is not "82XT")
            return false;
        using var zone = OpenZone();
        if (Invoke(zone, "IsSupportIGPUMode") == 0 ||
            (Invoke(zone, "IsSupportGSync") != 0 && Invoke(zone, "GetGSyncStatus") != 0)) return false;
        if (Invoke(zone, "GetIGPUModeStatus") is not (1 or 2)) return false;
        Invoke(zone, "SetIGPUModeStatus", "mode", 0);
        return true;
    }

    public void NotifyPresence(bool present)
    {
        using var zone = OpenZone();
        Invoke(zone, "NotifyDGPUStatus", "status", present ? 1u : 0u);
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
        return (uint)output["Data"];
    }
}
