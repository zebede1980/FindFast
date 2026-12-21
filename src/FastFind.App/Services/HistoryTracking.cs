using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using FastFind.Core;
using FastFind.Core.Api;
using FastFind.Core.Browse;
using FastFind.Core.Indexing;
using FastFind.Core.Usage;

namespace FastFind.App.Services;

/// <summary>Somewhere recorded daily. <see cref="Identity"/> is empty for a drive recorded automatically: it is looked up when the snapshot is taken.</summary>
public sealed record HistoryLocation(string Root, string Identity, int Days)
{
    /// <summary>
    /// How long file lists are kept. For a whole drive they are several times the size of the folder totals (tens of
    /// megabytes a day for a full C:), so they only go back a week; a folder keeps both for as long as was asked.
    /// </summary>
    [JsonIgnore]
    public int FileDays => IsWholeDrive(Root) ? Math.Min(Days, 7) : Days;

    public static bool IsWholeDrive(string root) => string.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase);
    public bool IsAt(string root) => Root.Equals(root, StringComparison.OrdinalIgnoreCase);
}
public sealed record FileChange(string Path, string State, long? Before, long? Now, string? Previous = null)
{
    public long Delta => (Now ?? 0) - (Before ?? 0);
}

public sealed partial class DiskHistory
{
    private readonly record struct Stamp(long Size, long Modified);
    public static string Storage => Path.Combine(Logger.Directory, "History");
    private string FileDirectory => Path.Combine(_folder, "Files");

    private IEnumerable<(string Path, Stamp Value)> Entries(CancellationToken ct)
    {
        for (int i = 1; i < Source.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (Source.IsDirectory(i) || Source.IsRemoved(i)) continue;
            var path = Source.GetPath(i);
            if (!PathUtil.IsSameOrInside(path, Storage)) yield return (path, new(Source.Size(i), Source.ModifiedFileTime(i)));
        }
    }

    public string[] RecordFiles(DateTime date, CancellationToken ct, int keep)
    {
        Directory.CreateDirectory(FileDirectory);
        string target = Path.Combine(FileDirectory, date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".gz");
        if (!File.Exists(target))
        {
            try
            {
                StagedFile.Write(target, file =>
                {
                    using var writer = new BinaryWriter(new GZipStream(file, CompressionLevel.Fastest, true));
                    foreach (var (path, value) in Entries(ct))
                    {
                        writer.Write(path);
                        writer.Write(value.Size);
                        writer.Write(value.Modified);
                    }
                    writer.Write("");
                });
            }
            catch (IOException) when (File.Exists(target)) { }
        }
        var files = Directory.GetFiles(FileDirectory, "????-??-??.gz").OrderDescending(StringComparer.Ordinal).ToArray();
        keep = Math.Clamp(keep, 1, 365);
        foreach (var old in files.Skip(keep)) File.Delete(old);
        return files.Take(keep).ToArray();
    }

    private static IEnumerable<(string Path, Stamp Value)> ReadSavedFiles(string file, CancellationToken ct)
    {
        using var reader = new BinaryReader(new GZipStream(File.OpenRead(file), CompressionMode.Decompress));
        while (reader.ReadString() is { Length: > 0 } path)
        {
            ct.ThrowIfCancellationRequested();
            yield return (path, new(reader.ReadInt64(), reader.ReadInt64()));
        }
    }

    public List<FileChange> Changes(string file, CancellationToken ct, string? end = null)
    {
        var previous = ReadSavedFiles(file, ct).ToDictionary(row => row.Path, row => row.Value, StringComparer.OrdinalIgnoreCase);
        var result = new List<FileChange>();
        var added = new List<(string Path, Stamp Value)>();
        foreach (var (path, value) in end == null ? Entries(ct) : ReadSavedFiles(end, ct))
        {
            if (!previous.Remove(path, out var old)) added.Add((path, value));
            else if (old != value) result.Add(new(path, "Modified", old.Size, value.Size));
        }
        // Size and timestamp are only a hint. Avoid pairing ambiguous or empty files.
        var removed = previous.ToLookup(pair => pair.Value);
        foreach (var group in added.GroupBy(a => a.Value))
        {
            ct.ThrowIfCancellationRequested();
            var matches = removed[group.Key];
            if (group.Key.Size > 0 && group.Key.Modified > 0 && group.Count() == 1 && matches.Count() == 1)
            {
                var from = matches.First().Key;
                previous.Remove(from);
                result.Add(new(group.First().Path, "Possible move", group.Key.Size, group.Key.Size, from));
            }
            else foreach (var item in group) result.Add(new(item.Path, "Created", null, item.Value.Size));
        }
        foreach (var (path, value) in previous) result.Add(new(path, "Removed", value.Size, null));
        return result.OrderByDescending(c => Math.Abs(c.Delta)).ToList();
    }
}

/// <summary>
/// Takes the day's first snapshot of each indexed local drive, and of anything else the user asked for, while the
/// desktop app is running, including in the tray. Without this there would be no "before" to compare with until
/// somebody happened to open the history.
/// </summary>
internal sealed class HistoryTracking : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    /// <summary>How long an automatically recorded drive keeps its folder totals.</summary>
    internal const int DriveDays = 90;

    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<HistoryLocation, DateTime> _saved = new();
    private bool _running;

    public HistoryTracking()
    {
        _timer.Tick += Tick;
        _timer.Start();
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (_running) return;
        _running = true;
        _timer.Interval = TimeSpan.FromMinutes(10);
        var ct = _stop.Token;
        bool recorded = false;
        try
        {
            foreach (var location in Planned(App.Settings, App.Index.Volumes))
            {
                var today = DateTime.Today;
                if (_saved.GetValueOrDefault(location) == today || ct.IsCancellationRequested) continue;
                try
                {
                    recorded |= await RunQuietly(() => Capture(App.Index, DiskHistory.Storage, location, today, ct));
                    _saved[location] = today;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Logger.Warn($"Daily history for {location.Root}: {ex.Message}"); }
            }
        }
        finally { _running = false; }
        // Measuring a big drive takes a few hundred megabytes for a moment. FastFind may now sit in the tray for hours, so
        // hand it back. Only a blocking collection does (a pause of some milliseconds); a background one keeps most of it.
        if (recorded) _ = Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true));
    }

    /// <summary>Everything to record today: what the user asked for by name, then every other indexed local drive unless they have left it out.</summary>
    internal static List<HistoryLocation> Planned(Settings settings, IReadOnlyList<VolumeInfo> volumes)
    {
        var plan = settings.HistoryLocations.ToList();
        if (settings.DailyHistory)
            plan.AddRange(volumes
                .Where(v => v is { Status: VolumeStatus.Ready, IsNetwork: false } && !plan.Any(p => p.IsAt(v.Root))
                            && !settings.HistorySkipped.Contains(v.Root, StringComparer.OrdinalIgnoreCase))
                .Select(v => new HistoryLocation(v.Root, "", DriveDays)));
        return plan;
    }

    /// <summary>
    /// Records <paramref name="root"/> daily from now on, or stops when <paramref name="days"/> is null. A drive goes back
    /// to being recorded automatically when that is what was asked for, and is remembered as left out when stopped.
    /// Returns what will be recorded, or null.
    /// </summary>
    internal static HistoryLocation? SetDaily(Settings settings, IReadOnlyList<VolumeInfo> volumes, string root, string identity, int? days)
    {
        settings.HistoryLocations.RemoveAll(l => l.IsAt(root));
        settings.HistorySkipped.RemoveAll(r => r.Equals(root, StringComparison.OrdinalIgnoreCase));
        var automatic = Planned(settings, volumes).FirstOrDefault(l => l.IsAt(root));
        if (days is not { } wanted)
        {
            if (automatic != null) settings.HistorySkipped.Add(automatic.Root);
            return null;
        }
        if (automatic?.Days == wanted) return automatic;
        var chosen = new HistoryLocation(root, identity, wanted);
        settings.HistoryLocations.Add(chosen);
        return chosen;
    }

    /// <summary>Runs the work on a thread of its own at low priority, so a snapshot never competes with what the user is doing.</summary>
    private static Task<bool> RunQuietly(Func<bool> work)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "FastFind daily history" }.Start();
        return done.Task;
    }

    /// <summary>Takes the day's snapshot. False when there already is one.</summary>
    internal static bool Capture(IIndexService index, string storage, HistoryLocation location, DateTime day, CancellationToken ct)
    {
        string identity = PathUtil.FolderIdentity(location.Root);
        if (location.Identity.Length == 0) location = location with { Identity = identity };
        if (identity.Length != 0 && DiskHistory.Recorded(storage, location, day)) return false;
        if (identity.Length == 0 || identity != location.Identity)
            throw new IOException("Tracked folder unavailable or replaced.");
        var clock = Stopwatch.StartNew();
        var tree = MeasureForSchedule(index, location.Root, ct);
        if (tree.RootIdentity != location.Identity || PathUtil.FolderIdentity(location.Root) != location.Identity)
            throw new IOException("Folder identity changed.");
        var history = new DiskHistory(storage, tree);
        history.Record(day, ct, location.Days);
        history.RecordFiles(day, ct, location.FileDays);
        Logger.Info($"Daily history: recorded {location.Root} in {clock.Elapsed.TotalSeconds:F1}s");
        return true;
    }

    /// <summary>
    /// Measures without anybody waiting for it, so it can afford to be strict: a half-finished index or an unreadable
    /// folder would be saved as the day's baseline and look like deletions, so it gives up and is tried again later.
    /// </summary>
    private static SizeTree MeasureForSchedule(IIndexService index, string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var covering = index.Volumes.FirstOrDefault(v => v.Covers(root));
        if (covering?.Error != null) throw new IOException(covering.Error);
        if (covering == null && index.Volumes.Any(v => root.StartsWith(v.Root, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Waiting for drive indexing to finish.");
        if (covering is { ProgressText.Length: > 0 }) throw new IOException("Waiting for the index to refresh.");
        if (covering != null && SizeTreeLoader.FromIndex(index, root, ct) is { } tree) return tree;
        // Reading a whole drive from disk takes minutes; not something to start unasked because the index went away for a moment.
        if (HistoryLocation.IsWholeDrive(root)) throw new IOException("The index has nothing for this drive yet.");
        return SizeTreeLoader.FromDisk(root, null, ct, requireComplete: true);
    }

    internal static async Task<SizeTree> Measure(IIndexService index, string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var covering = index.Volumes.FirstOrDefault(v => v.Covers(root));
        if (covering?.Error != null) throw new IOException(covering.Error);
        if (covering != null && await SizeTreeLoader.FromIndexAsync(index, root, null, ct) is { } tree) return tree;
        return SizeTreeLoader.FromDisk(root, null, ct);
    }

    public void Dispose() { _timer.Stop(); _stop.Cancel(); }
}
