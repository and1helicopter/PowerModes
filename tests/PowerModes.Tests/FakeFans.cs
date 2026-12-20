using PowerModes.Core;
using PowerModes.Service;

namespace PowerModes.Tests;

// Records every firmware call and can fail at any step. Writes are the calls that change something.
internal sealed class FakeFans : IFanHardware
{
    public uint Live = LenovoFirmware.Performance;
    public uint Saved = LenovoFirmware.Performance;
    public bool IsCustomRefused;
    public bool IsRtx = true;
    public bool IsAwake = true;
    public int[] Curve = [.. FanCurve.Default];
    public int ReadbackLength = FanCurve.Points;
    public FanSupport Support = new SimulatedFans().ReadSupport();
    public Func<string, bool> Fails = _ => false;

    public Dictionary<uint, uint> Features { get; } = new()
    {
        [LenovoFirmware.FullSpeed] = 0,
        [LenovoFirmware.GpuTemperatureLimit] = 87,
        [LenovoFirmware.Fan1Rpm] = 4400,
        [LenovoFirmware.Fan2Rpm] = 4300,
        [LenovoFirmware.GpuTemperature] = 61
    };

    public List<string> Writes { get; } = [];
    public List<string> Reads { get; } = [];
    public int SavedReads => Reads.Count(read => read == "saved");
    public IEnumerable<string> GpuWrites => Writes.Where(write => write.StartsWith("gpu"));

    public void Forget()
    {
        Writes.Clear();
        Reads.Clear();
    }

    public void PressFnQ(uint mode) => Live = Saved = mode;

    public FanSupport ReadSupport()
    {
        Read("support");
        return Support;
    }

    public uint ReadLiveMode()
    {
        Read("live");
        return Live;
    }

    public uint ReadSavedMode()
    {
        Read("saved");
        return Saved;
    }

    public void SetMode(uint mode)
    {
        Write($"mode {mode}");
        Saved = mode;
        Live = mode == LenovoFirmware.Custom && IsCustomRefused ? LenovoFirmware.Balanced : mode;
    }

    public uint ReadFeature(uint id)
    {
        Read($"feature {Name(id)}");
        return Features.GetValueOrDefault(id);
    }

    public void WriteFeature(uint id, uint value)
    {
        Write($"{Name(id)} {value}");
        Features[id] = value;
    }

    public int[] ReadCurve()
    {
        Read("curve");
        return [.. Curve.Append(FanCurve.MaximumLevel).Take(ReadbackLength)];
    }

    public void WriteCurve(IReadOnlyList<int> levels)
    {
        Write($"curve {string.Join(',', levels)}");
        Curve = [.. levels];
    }

    public bool IsRtxPresent() => IsRtx;

    public bool IsRtxAwake() => IsAwake;

    private void Read(string call)
    {
        Reads.Add(call);
        if (Fails("read " + call)) throw new InvalidOperationException(call);
    }

    private void Write(string call)
    {
        if (Fails(call)) throw new InvalidOperationException(call);
        Writes.Add(call);
    }

    private static string Name(uint id) => id switch
    {
        LenovoFirmware.GpuConfigurableTgp => "gpuTgp",
        LenovoFirmware.GpuBoost => "gpuBoost",
        LenovoFirmware.GpuTotalPower => "gpuTotal",
        LenovoFirmware.GpuDynamicBoost => "gpuDynamic",
        LenovoFirmware.GpuTemperatureLimit => "gpuLimit",
        LenovoFirmware.FullSpeed => "fullSpeed",
        _ => id.ToString("X8")
    };
}
