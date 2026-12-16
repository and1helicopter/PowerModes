using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using PowerModes.Core;

namespace PowerModes.Service;

public sealed class UxtuCliAdapter(IPowerPlanAdapter powerPlan, bool dryRun) : IModeApplier
{
    public static readonly string CliPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        @"JamesCJ60\Universal x86 Tuning Utility\Universal X86 Tuning Utility CLI.exe");

    public async Task ApplyAsync(ApplyPlan plan, CancellationToken cancellationToken = default)
    {
        if (dryRun) throw new InvalidOperationException("UXTU disabled in dry-run.");
        if (!File.Exists(CliPath)) throw new FileNotFoundException("UXTU CLI не найден.");
        var start = new ProcessStartInfo(CliPath)
        {
            WorkingDirectory = Path.GetDirectoryName(CliPath)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in ModeEngine.BuildPlan(plan.Mode, plan.Settings).UxtuArguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить UXTU.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(3500);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("UXTU не отвечает.");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException($"UXTU вернул код {process.ExitCode}.");
        await powerPlan.ApplyAsync(plan, cancellationToken);
    }
}

public interface IPowerPlanAdapter
{
    Task ApplyAsync(ApplyPlan plan, CancellationToken cancellationToken = default);
}

public sealed class PowerCfgAdapter(string backupPath, bool dryRun) : IPowerPlanAdapter
{
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid Boost = new("be337238-0d82-4146-a960-4f3749d470c7");
    private static readonly Guid Epp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid Frequency = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    private sealed record Original(Guid Scheme, Guid Setting, bool Ac, uint Value);
    private List<Original>? _backup;
    private bool _dirty;

    public Task ApplyAsync(ApplyPlan plan, CancellationToken cancellationToken = default)
    {
        if (dryRun) throw new InvalidOperationException("Power plan disabled in dry-run.");
        cancellationToken.ThrowIfCancellationRequested();
        if (_backup == null)
            _backup = File.Exists(backupPath)
                ? JsonSerializer.Deserialize<List<Original>>(File.ReadAllText(backupPath), Protocol.Json) ?? throw new JsonException()
                : [];
        Check(PowerGetActiveScheme(0, out var pointer));
        Guid scheme;
        try { scheme = Marshal.PtrToStructure<Guid>(pointer); }
        finally { LocalFree(pointer); }
        Change(Boost, (uint)plan.BoostMode);
        Change(Epp, (uint)plan.Epp);
        Change(Frequency, (uint)plan.MaximumFrequencyMhz);
        if (_dirty)
        {
            Check(PowerSetActiveScheme(0, scheme));
            _dirty = false;
        }
        return Task.CompletedTask;

        void Change(Guid setting, uint value)
        {
            foreach (var ac in new[] { true, false })
            {
                uint previous;
                Check(ac ? PowerReadACValueIndex(0, scheme, Processor, setting, out previous) :
                    PowerReadDCValueIndex(0, scheme, Processor, setting, out previous));
                if (previous == value) continue;
                if (!_backup.Any(x => x.Scheme == scheme && x.Setting == setting && x.Ac == ac))
                {
                    var extended = _backup.Append(new Original(scheme, setting, ac, previous)).ToList();
                    Storage.Save(backupPath, extended);
                    _backup = extended;
                }
                Check(ac ? PowerWriteACValueIndex(0, scheme, Processor, setting, value) :
                    PowerWriteDCValueIndex(0, scheme, Processor, setting, value));
                _dirty = true;
            }
        }
    }

    private static void Check(uint code)
    {
        if (code != 0) throw new Win32Exception((int)code);
    }

    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(nint root, in Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(nint root, in Guid scheme, in Guid group, in Guid id, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(nint root, in Guid scheme, in Guid group, in Guid id, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(nint root, in Guid scheme, in Guid group, in Guid id, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(nint root, in Guid scheme, in Guid group, in Guid id, uint value);
}
