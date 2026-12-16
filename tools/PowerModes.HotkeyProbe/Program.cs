using System.Diagnostics;
using System.Management;
using System.Security.Principal;
using System.Text;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Run in a focused interactive console.");
            return 2;
        }
        var index = Array.IndexOf(args, "--seconds");
        var duration = index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var seconds)
            ? Math.Clamp(seconds, 5, 600) : 60;
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"powermodes-hotkey-probe-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        using var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        using var stream = new StreamWriter(path, false, Encoding.UTF8) { AutoFlush = true };
        var log = TextWriter.Synchronized(stream);
        var watchers = new List<ManagementEventWatcher>();
        log.WriteLine($"Start {DateTimeOffset.Now:O} elevated={elevated} seconds={duration}");
        Console.WriteLine($"Keep this console focused. Only backtick counts and Lenovo event IDs are recorded. Esc stops the test.\n{path}");
        if (elevated) Subscribe(log, watchers);
        else
        {
            const string message = "WMI events unavailable without elevation.";
            Console.WriteLine(message);
            log.WriteLine(message);
        }
        try
        {
            var timer = Stopwatch.StartNew();
            var phase = -1;
            int[] counts = [0, 0, 0];
            string[] prompts = ["Press Fn + backtick five times.", "Press plain backtick five times.", "Repeat both, or press Esc."];
            while (timer.Elapsed.TotalSeconds < duration)
            {
                var current = Math.Min(2, (int)(timer.Elapsed.TotalSeconds * 3 / duration));
                if (current != phase)
                {
                    phase = current;
                    Console.WriteLine(prompts[phase]);
                    log.WriteLine($"{DateTimeOffset.Now:O} {prompts[phase]}");
                }
                if (!Console.KeyAvailable) { Thread.Sleep(25); continue; }
                var key = Console.ReadKey(intercept: true).Key;
                if (key == ConsoleKey.Escape) break;
                if (key == ConsoleKey.Oem3) counts[phase]++;
            }
            var result = $"Backtick counts: Fn {counts[0]}, plain {counts[1]}, repeat {counts[2]}";
            Console.WriteLine(result);
            log.WriteLine(result);
        }
        finally
        {
            foreach (var watcher in watchers)
            {
                watcher.Stop();
                watcher.Dispose();
            }
        }
        return 0;
    }

    private static void Subscribe(TextWriter log, List<ManagementEventWatcher> watchers)
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\WMI");
            scope.Connect();
            using var classes = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT __CLASS FROM meta_class WHERE __CLASS LIKE 'LENOVO_%EVENT'"));
            foreach (ManagementObject item in classes.Get())
            {
                var name = item["__CLASS"]?.ToString();
                if (string.IsNullOrEmpty(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) continue;
                try
                {
                    var watcher = new ManagementEventWatcher(scope, new WqlEventQuery($"SELECT * FROM {name}"));
                    watcher.EventArrived += (_, e) =>
                    {
                        var codes = e.NewEvent.Properties.Cast<PropertyData>()
                            .Where(p => p.Name is "EventCode" or "EventId" or "EventID" or "Code")
                            .Select(p => $"{p.Name}={p.Value}");
                        log.WriteLine($"{DateTimeOffset.Now:O} {name} {string.Join(' ', codes)}");
                    };
                    watcher.Start();
                    watchers.Add(watcher);
                }
                catch (ManagementException error) { log.WriteLine(error.Message); }
            }
            log.WriteLine($"Subscribed to {watchers.Count} Lenovo event classes.");
        }
        catch (Exception error) { log.WriteLine($"WMI unavailable: {error.Message}"); }
    }
}
