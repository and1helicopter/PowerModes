using System.Diagnostics;
using System.Globalization;
using Samples = System.Collections.Generic.IReadOnlyCollection<System.Collections.Generic.KeyValuePair<long, PowerModes.Core.UsageSample>>;

namespace PowerModes.Tray;

internal sealed record UsageReading(UsageSummary Summary, bool HasReadError = false);

// One file per UTC day, one 8-byte slot per second. A missing or zero slot means no data, so neither
// a short file nor an interrupted write needs repair.
internal static class UsageFiles
{
    public const int DaySeconds = 86_400;
    private const int KeptDays = 7;
    private const int ChunkSlots = 8_192;
    private const string Prefix = "usage-v1-";
    private const string Extension = ".bin";
    private const string DateFormat = "yyyy-MM-dd";
    public const string Pattern = Prefix + "*" + Extension;

    public static string FolderPath(bool preview) => Path.Combine(Path.GetDirectoryName(Locale.FilePath(preview))!, "usage");

    public static string PathOf(string folder, long day) => Path.Combine(folder,
        Prefix + DateOnly.FromDateTime(DateTime.UnixEpoch).AddDays((int)day).ToString(DateFormat, CultureInfo.InvariantCulture) + Extension);

    public static void Write(string folder, Samples samples)
    {
        Directory.CreateDirectory(folder);
        Span<byte> slot = stackalloc byte[UsageSample.Size];
        foreach (var day in samples.GroupBy(sample => sample.Key / DaySeconds))
        {
            using var file = new FileStream(PathOf(folder, day.Key), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
            foreach (var (second, sample) in day.OrderBy(sample => sample.Key))
            {
                var offset = second % DaySeconds * UsageSample.Size;
                // Every seek writes the buffer out, so neighbouring seconds go without one.
                if (file.Position != offset) file.Position = offset;
                sample.Write(slot);
                file.Write(slot);
            }
        }
    }

    public static void DeleteExpired(string folder, long today)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var path in Directory.GetFiles(folder, Pattern))
            {
                if (DayOf(Path.GetFileName(path)) < today - KeptDays) Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Debug.WriteLine(error); }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // One busy file must not keep the others. The next cleanup tries again.
            Debug.WriteLine(error);
        }
    }

    // Null for a file that PowerModes did not name.
    private static long? DayOf(string name) =>
        name.Length == Prefix.Length + DateFormat.Length + Extension.Length
        && DateOnly.TryParseExact(name.AsSpan(Prefix.Length, DateFormat.Length), DateFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)
            ? date.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber : null;

    // Samples that are not in a file yet replace what the file has for the same second.
    public static UsageReading Read(string folder, Samples unsaved, UsagePeriod period, long now)
    {
        var builder = new UsageSummaryBuilder(period, now);
        var chunk = new byte[ChunkSlots * UsageSample.Size];
        var hasError = false;
        for (var day = builder.FirstSecond / DaySeconds; day <= now / DaySeconds; day++)
        {
            var start = day * DaySeconds;
            var end = Math.Min(start + DaySeconds, now + 1);
            using var file = Open(PathOf(folder, day), ref hasError);
            for (var first = Math.Max(start, builder.FirstSecond); first < end; first += ChunkSlots)
            {
                var slots = chunk.AsSpan(0, (int)Math.Min(ChunkSlots, end - first) * UsageSample.Size);
                slots.Clear();
                ReadSlots(file, (first - start) * UsageSample.Size, slots, ref hasError);
                AddSlots(builder, first, slots, unsaved);
            }
        }
        return new(builder.Build(), hasError);
    }

    private static FileStream? Open(string path, ref bool hasError)
    {
        try { return new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
            hasError = true;
            return null;
        }
    }

    private static void ReadSlots(FileStream? file, long offset, Span<byte> slots, ref bool hasError)
    {
        if (file == null) return;
        var length = 0;
        try
        {
            file.Position = offset;
            length = file.ReadAtLeast(slots, slots.Length, throwOnEndOfStream: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
            hasError = true;
        }
        // Drops half a slot at the end of the file.
        slots[(length - length % UsageSample.Size)..].Clear();
    }

    private static void AddSlots(UsageSummaryBuilder builder, long first, Span<byte> slots, Samples unsaved)
    {
        var count = slots.Length / UsageSample.Size;
        foreach (var (second, sample) in unsaved)
        {
            if (second >= first && second < first + count) sample.Write(slots[((int)(second - first) * UsageSample.Size)..]);
        }
        for (var index = 0; index < count; index++)
        {
            var sample = UsageSample.Read(slots.Slice(index * UsageSample.Size, UsageSample.Size));
            if (sample != default) builder.Add(first + index, sample);
        }
    }
}

// Collects one sample a second and saves a minute at a time in the background. Record belongs to the UI thread,
// Save and Read may run on any thread. Errors stay here: recording must never disturb the app.
// Tests replace write to act while a write is running.
internal sealed class UsageRecorder(string folder, Action<string, Samples>? write = null)
{
    private const int SavedSeconds = 60;
    private const int KeptSeconds = 600;
    private readonly Action<string, Samples> _write = write ?? UsageFiles.Write;
    private readonly Lock _memory = new();
    private readonly Lock _disk = new();
    private readonly OrderedDictionary<long, UsageSample> _unsaved = []; // in order of arrival
    private long _batchStart;
    private long? _cleanedDay;

    public bool HasWriteError { get; private set; }

    // The last background write or cleanup.
    internal Task Work { get; private set; } = Task.CompletedTask;

    // Called after every poll, without a sample when nothing may be recorded.
    public void Record(long now, UsageSample? sample)
    {
        if (sample is { } value) Keep(now, value);
        if (!Work.IsCompleted) return;
        var day = now / UsageFiles.DaySeconds;
        var isNewDay = day != _cleanedDay;
        var isMinuteOver = IsMinuteOver(now);
        if (!isNewDay && !isMinuteOver) return;
        _cleanedDay = day;
        if (isMinuteOver) _batchStart = now;
        Work = Task.Run(() =>
        {
            if (isMinuteOver) Save();
            if (isNewDay) UsageFiles.DeleteExpired(folder, day);
        });
    }

    private void Keep(long second, UsageSample sample)
    {
        lock (_memory)
        {
            if (_unsaved.Count == 0) _batchStart = second;
            _unsaved.Remove(second);
            _unsaved.Add(second, sample);
            while (_unsaved.Count > KeptSeconds) _unsaved.RemoveAt(0);
        }
    }

    private bool IsMinuteOver(long now)
    {
        lock (_memory)
        {
            // The clock may have been set back.
            return _unsaved.Count > 0 && (now < _batchStart || now - _batchStart >= SavedSeconds - 1);
        }
    }

    public void Save()
    {
        lock (_disk)
        {
            var batch = Snapshot();
            if (batch.Length == 0) return;
            try
            {
                _write(folder, batch);
                Forget(batch);
                HasWriteError = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(error);
                HasWriteError = true;
            }
        }
    }

    private KeyValuePair<long, UsageSample>[] Snapshot()
    {
        lock (_memory) return [.. _unsaved];
    }

    // A second that was recorded again during the write stays for the next one.
    private void Forget(KeyValuePair<long, UsageSample>[] batch)
    {
        lock (_memory)
        {
            foreach (var (second, sample) in batch)
            {
                if (_unsaved.TryGetValue(second, out var current) && current == sample) _unsaved.Remove(second);
            }
        }
    }

    // Takes the unsaved samples before opening a file, so a write in between cannot hide them.
    public UsageReading Read(UsagePeriod period, long now) => UsageFiles.Read(folder, Snapshot(), period, now);
}
