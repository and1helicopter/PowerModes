using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting.WindowsServices;
using PowerModes.Core;
using PowerModes.Service;

var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PowerModes");
if (args is ["--dry-run"] or ["--dry-run", "--data", _])
{
    var folder = args.Length == 3 ? Path.GetFullPath(args[2]) :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerModes", "Preview");
    Directory.CreateDirectory(folder);
    Console.WriteLine($"SIMULATED {folder}");
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    await new Server(folder, null).RunAsync(stop.Token);
    return 0;
}

if (args is ["--service"] && WindowsServiceHelpers.IsWindowsService() && WindowsIdentity.GetCurrent().IsSystem)
{
    var owner = new SecurityIdentifier(File.ReadAllText(Path.Combine(data, "owner.sid")).Trim());
    ServiceBase.Run(new LegionService(new Server(data, owner)));
    return 0;
}
Console.Error.WriteLine("Use --dry-run. Hardware control requires an installed Windows service.");
return 2;

internal sealed class LegionService : ServiceBase
{
    private readonly Server _server;
    private readonly CancellationTokenSource _stop = new();
    private Task? _task;
    public LegionService(Server server)
    {
        ServiceName = "PowerModes";
        CanHandlePowerEvent = true;
        CanShutdown = true;
        _server = server;
    }
    protected override void OnStart(string[] args)
    {
        _task = Task.Run(() => _server.RunAsync(_stop.Token));
        _ = _task.ContinueWith(t =>
        {
            EventLog.WriteEntry(t.Exception!.ToString(), System.Diagnostics.EventLogEntryType.Error);
            Environment.Exit(1);
        }, TaskContinuationOptions.OnlyOnFaulted);
    }
    protected override bool OnPowerEvent(PowerBroadcastStatus status)
    {
        if (status is PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeCritical or PowerBroadcastStatus.ResumeSuspend)
            _server.Resume();
        return true;
    }
    protected override void OnShutdown() => OnStop();
    protected override void OnStop()
    {
        _stop.Cancel();
        _task?.GetAwaiter().GetResult();
    }
}

internal sealed class Server(string folder, SecurityIdentifier? owner)
{
    private int _resume;
    public void Resume() => Interlocked.Increment(ref _resume);

    private NamedPipeServerStream CreatePipe()
    {
        const PipeOptions options = PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance;
        if (owner == null)
            return new(Protocol.PreviewPipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options | PipeOptions.CurrentUserOnly);
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new(owner, PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Protocol.ServicePipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options, 0, 0, acl);
    }

    public async Task RunAsync(CancellationToken stop)
    {
        var preview = owner == null;
        using var pipe = CreatePipe();
        using var reader = new EnvironmentReader(preview ? Path.Combine(folder, "dry-run-state.json") : null);
        IModeApplier applier = preview ? new SimulatedModeApplier() :
            new UxtuCliAdapter(new PowerCfgAdapter(Path.Combine(folder, "power-backup.json"), false), false);
        var control = new Controller(Path.Combine(folder, "settings.json"), applier, preview);
        var buffer = new byte[Protocol.MaxRequest];
        var next = Environment.TickCount64;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var connected = pipe.WaitForConnectionAsync(stop);
                while (true)
                {
                    var wait = next - Environment.TickCount64;
                    if (wait <= 0)
                    {
                        await Respond(null);
                        next = Environment.TickCount64 + 1000;
                    }
                    else if (await Task.WhenAny(connected, Task.Delay((int)wait, stop)) == connected) break;
                    stop.ThrowIfCancellationRequested();
                }
                await connected;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(2000);
                    Request? request = null;
                    try
                    {
                        var used = 0;
                        while (used < buffer.Length)
                        {
                            var count = await pipe.ReadAsync(buffer.AsMemory(used), timeout.Token);
                            if (count == 0) break;
                            var end = Array.IndexOf(buffer, (byte)'\n', used, count);
                            if (end >= 0)
                            {
                                request = JsonSerializer.Deserialize<Request>(buffer.AsSpan(0, end), Protocol.Json);
                                break;
                            }
                            used += count;
                        }
                    }
                    catch (JsonException) { }
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    var reply = request == null ? new Reply(Error: "Некорректный запрос.") : await Respond(request);
                    timeout.CancelAfter(2000);
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, Protocol.Json) + "\n"), timeout.Token);
                    await pipe.FlushAsync(timeout.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                finally { pipe.Disconnect(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { control.ReleaseGraphics(); }

        async Task<Reply> Respond(Request? request)
        {
            try
            {
                var env = reader.Sample(control.Config.Rules, Volatile.Read(ref _resume));
                return new(await control.UpdateAsync(request, env, reader.Sensors, Environment.TickCount64, stop));
            }
            catch (ArgumentOutOfRangeException) { return new(Error: "Значение выходит за допустимые пределы режима."); }
            catch (ArgumentException e) { return new(Error: e.Message); }
            catch (JsonException) { return new(Error: "Проверьте файл dry-run-state.json."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(Error: "Ошибка доступа к данным. " + ex.Message);
            }
        }
    }
}
