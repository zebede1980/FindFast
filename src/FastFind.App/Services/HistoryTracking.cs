using System.IO;
using System.IO.Compression;
using System.Windows.Threading;
using FastFind.Core;
using FastFind.Core.Api;
using FastFind.Core.Browse;
using FastFind.Core.Usage;

namespace FastFind.App.Services;

public sealed record HistoryLocation(string Root, string Identity, int Days);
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

/// <summary>Only track explicitly enrolled roots while the desktop app is running, including in the tray.</summary>
internal sealed class HistoryTracking : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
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
        try
        {
            foreach (var location in App.Settings.HistoryLocations.ToArray())
            {
                var today = DateTime.Today;
                if (_saved.GetValueOrDefault(location) == today || ct.IsCancellationRequested) continue;
                try
                {
                    await Task.Run(() => Capture(App.Index, DiskHistory.Storage, location, today, ct), ct);
                    _saved[location] = today;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Logger.Warn($"Daily history for {location.Root}: {ex.Message}"); }
            }
        }
        finally { _running = false; }
    }

    internal static async Task Capture(IIndexService index, string storage, HistoryLocation location, DateTime day, CancellationToken ct)
    {
        if (DiskHistory.Recorded(storage, location, day)) return;
        if (location.Identity.Length == 0 || PathUtil.FolderIdentity(location.Root) != location.Identity)
            throw new IOException("Tracked folder unavailable or replaced.");
        var tree = await Measure(index, location.Root, ct, scheduled: true);
        if (tree.RootIdentity != location.Identity || PathUtil.FolderIdentity(location.Root) != location.Identity)
            throw new IOException("Folder identity changed.");
        var history = new DiskHistory(storage, tree);
        history.Record(day, ct, location.Days);
        history.RecordFiles(day, ct, location.Days);
    }

    internal static async Task<SizeTree> Measure(IIndexService index, string root, CancellationToken ct, bool scheduled = false)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var covering = index.Volumes.FirstOrDefault(v => v.Covers(root));
        if (covering?.Error != null) throw new IOException(covering.Error);
        if (scheduled && covering == null && index.Volumes.Any(v => root.StartsWith(v.Root, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Waiting for drive indexing to finish.");
        if (scheduled && covering?.IsNetwork == true && covering.ProgressText.Length != 0)
            throw new IOException("Waiting for network refresh.");
        if (covering != null && await SizeTreeLoader.FromIndexAsync(index, root, null, ct) is { } tree) return tree;
        return SizeTreeLoader.FromDisk(root, null, ct, requireComplete: scheduled);
    }

    public void Dispose() { _timer.Stop(); _stop.Cancel(); }
}
