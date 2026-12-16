using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PowerModes.Tray;

internal sealed class UserPreferences(bool simulated)
{
    private const string GpuPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "PowerModes";
    private static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
    private static readonly string Backup = Path.Combine(Home, "gpu-originals.json");
    private static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Name, "Tray", "PowerModes.Tray.exe");
    public static bool InstalledHere => string.Equals(Environment.ProcessPath, Exe, StringComparison.OrdinalIgnoreCase);
    public static string? CheckUxtu()
    {
        try
        {
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JamesCJ60");
            var config = new DirectoryInfo(home).EnumerateFiles("user.config", SearchOption.AllDirectories)
                .Where(f => f.FullName.Contains("Universal_x86_Tuning_Util_", StringComparison.OrdinalIgnoreCase))
                .MaxBy(f => f.LastWriteTimeUtc);
            if (config == null) return "Настройки UXTU не найдены.";
            var settings = XDocument.Load(config.FullName).Descendants("setting")
                .Where(s => (string?)s.Attribute("name") is "AutoReapply" or "ApplyOnStart");
            if (settings.Any(s => string.Equals(s.Element("value")?.Value, "True", StringComparison.OrdinalIgnoreCase)))
                return "UXTU может перезаписывать лимиты. Отключите в нём AutoReapply и ApplyOnStart.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return "Не удалось проверить настройки UXTU.";
        }
    }
    private static string Command => $"\"{Exe}\" --installed";
    private Dictionary<string, string?>? _originals;

    public void Sync(Configuration config)
    {
        var desired = config.Rules.Where(r => r.ExecutablePath != null && r.Gpu != GpuPreference.Unchanged)
            .ToDictionary(r => r.ExecutablePath!, r => r.Gpu, StringComparer.OrdinalIgnoreCase);
        if (simulated)
        {
            var folder = Path.Combine(Home, "Preview");
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, "changes.log"),
                desired.Select(pair => $"SIMULATED HKCU {pair.Key} {GpuTokens.Merge(null, pair.Value)}")
                .Prepend($"SIMULATED Startup {config.Behavior.StartWithWindows}"));
            return;
        }
        if (!InstalledHere) throw new UnauthorizedAccessException();
        SetStartup(config.Behavior.StartWithWindows);
        SyncGpu(desired);
    }

    private static void SetStartup(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        var current = run.GetValue(Name);
        if (current != null && !Equals(current, Command)) throw new IOException("Имя PowerModes уже занято в автозагрузке.");
        if (enabled && current == null) run.SetValue(Name, Command);
        if (!enabled && current != null) run.DeleteValue(Name, false);
    }

    private void SyncGpu(Dictionary<string, GpuPreference> desired)
    {
        Directory.CreateDirectory(Home);
        _originals ??= new(File.Exists(Backup) ? JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(Backup))
            ?? throw new JsonException() : [], StringComparer.OrdinalIgnoreCase);
        if (_originals.Count == 0 && desired.Count == 0) return;
        using var gpu = Registry.CurrentUser.CreateSubKey(GpuPath);
        foreach (var (path, value) in _originals.ToArray())
        {
            if (desired.ContainsKey(path)) continue;
            if (value == null) gpu.DeleteValue(path, false);
            else gpu.SetValue(path, value);
            _originals.Remove(path);
            Persist();
        }
        foreach (var (path, preference) in desired)
        {
            var previous = gpu.GetValue(path) as string;
            if (_originals.TryAdd(path, previous))
            {
                try { Persist(); }
                catch { _originals.Remove(path); throw; }
            }
            var updated = GpuTokens.Merge(previous, preference)!;
            if (updated != previous) gpu.SetValue(path, updated);
        }
    }

    private void Persist()
    {
        File.WriteAllText(Backup + ".tmp", JsonSerializer.Serialize(_originals));
        File.Move(Backup + ".tmp", Backup, true);
    }

    public void Restore()
    {
        if (simulated || !InstalledHere) throw new InvalidOperationException();
        SetStartup(false);
        SyncGpu([]);
    }

    // An unprivileged process must not supply the tray with a fabricated service response.
    public static bool TrustedPipe(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) return false;
        var manager = OpenSCManager(null, null, 1);
        if (manager == 0) return false;
        try
        {
            var service = OpenService(manager, Name, 4);
            if (service == 0) return false;
            try
            {
                var status = new uint[9];
                return QueryServiceStatusEx(service, 0, status, 36, out _) && status[7] == pid && pid != 0;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [DllImport("kernel32")] private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle handle, out uint pid);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] private static extern nint OpenSCManager(string? host, string? db, uint access);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] private static extern nint OpenService(nint manager, string service, uint access);
    [DllImport("advapi32")] private static extern bool QueryServiceStatusEx(nint service, int level, [Out] uint[] data, uint size, out uint needed);
    [DllImport("advapi32")] private static extern bool CloseServiceHandle(nint handle);
}
