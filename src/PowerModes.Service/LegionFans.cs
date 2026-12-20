using System.Buffers.Binary;
using System.Management;
using Microsoft.Win32;
using PowerModes.Core;

namespace PowerModes.Service;

internal sealed record FirmwareCapability(uint Id, uint Flags, uint Default, uint Minimum, uint Maximum);

// Everything the hardware gate looks at. Read once, before the first write.
internal sealed record FanSupport(string? Manufacturer, string? Product, string? BiosVersion, uint SmartFanVersion,
    IReadOnlyList<int[]> CustomRpmRows, IReadOnlyList<FirmwareCapability> Capabilities);

internal sealed record GpuPower(uint ConfigurableTgp, uint Boost, uint Total, uint DynamicBoost);

// Lenovo firmware interface facts for 82XT with BIOS LYCN50WW. No hardware access here.
internal static class LenovoFirmware
{
    public const uint Quiet = 1;
    public const uint Balanced = 2;
    public const uint Performance = 3;
    public const uint Extreme = 224;
    public const uint Custom = 255;

    public const uint GpuBoost = 0x02010000;
    public const uint GpuConfigurableTgp = 0x02020000;
    public const uint GpuTemperatureLimit = 0x02030000;
    public const uint GpuTotalPower = 0x02040000;
    public const uint GpuDynamicBoost = 0x020B0000;
    public const uint FullSpeed = 0x04020000;
    public const uint Fan1Rpm = 0x04030001;
    public const uint Fan2Rpm = 0x04030002;
    public const uint GpuTemperature = 0x05050000;
    public const uint DefaultGpuTemperatureLimit = 87;

    private const int CurveBytes = 64;
    private const int CurveLevelsOffset = 6;
    private const uint SupportedSmartFan = 6;
    private const uint Writable = 7;
    private const uint CustomVariant = 0xFF00;
    private const uint PerformanceVariant = 0x0300;

    public static bool IsKnownMachine(string? manufacturer, string? product, string? biosVersion) =>
        manufacturer == "LENOVO" && product == "82XT" && biosVersion == "LYCN50WW";

    // Returns the performance-mode GPU power, or null when any condition of the gate fails.
    public static GpuPower? CheckSupport(FanSupport support)
    {
        if (!IsKnownMachine(support.Manufacturer, support.Product, support.BiosVersion)
            || support.SmartFanVersion != SupportedSmartFan
            || support.CustomRpmRows.Count == 0
            || support.CustomRpmRows.Any(row => !row.SequenceEqual(FanCurve.Rpm))) return null;

        FirmwareCapability? Find(uint id) => support.Capabilities.FirstOrDefault(c => c.Id == id);
        bool CanWrite(uint id) => Find(id) is { } found && (found.Flags & Writable) == Writable;
        uint? PerformanceDefault(uint id) =>
            CanWrite(id | CustomVariant) && Find(id | CustomVariant) is { } custom
            && Find(id | PerformanceVariant) is { } standard
            && standard.Default >= custom.Minimum && standard.Default <= custom.Maximum ? standard.Default : null;

        if (!CanWrite(FullSpeed) || !CanWrite(GpuTemperatureLimit | CustomVariant)) return null;
        return PerformanceDefault(GpuConfigurableTgp) is { } tgp && PerformanceDefault(GpuBoost) is { } boost
            && PerformanceDefault(GpuTotalPower) is { } total && PerformanceDefault(GpuDynamicBoost) is { } dynamic
            ? new(tgp, boost, total, dynamic) : null;
    }

    public static byte[] BuildCurvePayload(IReadOnlyList<int> levels)
    {
        // The BIOS does not check the range. A wrong level would read outside its RPM table.
        FanCurve.Validate(FanMode.Custom, levels.ToArray());
        var payload = new byte[CurveBytes];
        payload[0] = (byte)Custom; // selects the RPM row and temperature thresholds of Custom mode
        for (var i = 0; i < levels.Count; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(CurveLevelsOffset + i * 2), (ushort)levels[i]);
        return payload;
    }
}

// The only class that calls the Lenovo fan interface. Constructed by the installed service only.
internal sealed class LegionFans(LegionGraphics graphics) : IFanHardware
{
    private const string GameZone = "LENOVO_GAMEZONE_DATA";
    private const string OtherMethod = "LENOVO_OTHER_METHOD";
    private const string FanMethod = "LENOVO_FAN_METHOD";

    public FanSupport ReadSupport()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        var manufacturer = bios?.GetValue("SystemManufacturer") as string;
        var product = bios?.GetValue("SystemProductName") as string;
        var version = bios?.GetValue("BIOSVersion") as string;
        // Do not touch the WMI classes of an unknown machine.
        if (!LenovoFirmware.IsKnownMachine(manufacturer, product, version))
            return new(manufacturer, product, version, 0, [], []);

        var rows = ReadInstances("SELECT * FROM LENOVO_FAN_TABLE_DATA",
            item => (Mode: Convert.ToUInt32(item["Mode"]), Rpm: ToIntegers(item["FanTable_Data"])));
        var modes = ReadInstances("SELECT * FROM LENOVO_CAPABILITY_DATA_00", item => ToCapability(item, false));
        var limits = ReadInstances("SELECT * FROM LENOVO_CAPABILITY_DATA_01", item => ToCapability(item, true));
        return new(manufacturer, product, version, Convert.ToUInt32(Call(GameZone, "IsSupportSmartFan", "Data")),
            rows.Where(row => row.Mode == LenovoFirmware.Custom).Select(row => row.Rpm).ToArray(), [.. modes, .. limits]);
    }

    public uint ReadLiveMode() => Convert.ToUInt32(Call(GameZone, "GetThermalMode", "Data"));

    public uint ReadSavedMode() => Convert.ToUInt32(Call(GameZone, "GetSmartFanMode", "Data"));

    public void SetMode(uint mode)
    {
        // Extreme can cut power at once on a sibling controller. Nothing here may ever request it.
        if (mode is not (LenovoFirmware.Quiet or LenovoFirmware.Balanced or LenovoFirmware.Performance or LenovoFirmware.Custom))
            throw new ArgumentOutOfRangeException(nameof(mode));
        Call(GameZone, "SetSmartFanMode", null, ("Data", mode));
    }

    public uint ReadFeature(uint id) => Convert.ToUInt32(Call(OtherMethod, "GetFeatureValue", "value", ("IDs", id)));

    public void WriteFeature(uint id, uint value) => Call(OtherMethod, "SetFeatureValue", null, ("IDs", id), ("value", value));

    public int[] ReadCurve() => ToIntegers(Call(FanMethod, "Fan_Get_Table", "FanTable", ("FanID", (byte)1), ("SensorID", (byte)4)));

    public void WriteCurve(IReadOnlyList<int> levels) =>
        Call(FanMethod, "Fan_Set_Table", null, ("FanTable", LenovoFirmware.BuildCurvePayload(levels)));

    public bool IsRtxPresent() => graphics.Adapters().Rtx;

    public bool IsRtxAwake() => graphics.IsRtxAwake();

    private static FirmwareCapability ToCapability(ManagementObject item, bool hasRange) => new(
        Convert.ToUInt32(item["IDs"]), Convert.ToUInt32(item["Capability"]), Convert.ToUInt32(item["DefaultValue"]),
        hasRange ? Convert.ToUInt32(item["MinValue"]) : 0, hasRange ? Convert.ToUInt32(item["MaxValue"]) : 0);

    private static int[] ToIntegers(object? values) =>
        (values as Array ?? throw new InvalidDataException()).Cast<object>().Select(Convert.ToInt32).ToArray();

    private static List<T> ReadInstances<T>(string query, Func<ManagementObject, T> read)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", query);
        using var found = searcher.Get();
        List<T> results = [];
        foreach (ManagementObject item in found)
        {
            using (item) results.Add(read(item));
        }
        return results;
    }

    private static object? Call(string className, string method, string? output, params (string Name, object Value)[] arguments)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {className}");
        using var found = searcher.Get();
        using var target = found.Cast<ManagementObject>().First();
        using var input = target.GetMethodParameters(method);
        foreach (var (name, value) in arguments) input[name] = value;
        using var result = target.InvokeMethod(method, input, null);
        // Setters have no required output.
        return output == null ? null : result[output] ?? throw new InvalidDataException();
    }
}
