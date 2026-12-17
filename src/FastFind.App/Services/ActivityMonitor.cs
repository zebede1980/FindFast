using System.IO;
using System.Threading.Channels;

namespace FastFind.App.Services;

public sealed record ActivityRow(DateTime Time, string Action, string Path, string? Previous);

public sealed record FolderHeat(string Path, int Created, int Changed, int Deleted, int Renamed, int Total, double Heat)
{
    public static List<FolderHeat> Summarize(IEnumerable<ActivityRow> events)
    {
        var groups = events.GroupBy(e => System.IO.Path.GetDirectoryName(e.Path) ?? e.Path, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ToList();
        int max = groups.FirstOrDefault()?.Count() ?? 1;
        return groups.Select(g => new FolderHeat(g.Key, g.Count(e => e.Action == "Created"), g.Count(e => e.Action == "Changed"),
            g.Count(e => e.Action == "Deleted"), g.Count(e => e.Action == "Renamed"), g.Count(), (double)g.Count() / max)).ToList();
    }
}

/// <summary>Local to an open activity view. Do no disk IO on the watcher callback thread.</summary>
public sealed class ActivityMonitor : IDisposable
{
    public const int Capacity = 2000;
    private readonly Channel<ActivityRow> _queue = Channel.CreateBounded<ActivityRow>(Capacity);
    private readonly FileSystemWatcher _watcher = new() { IncludeSubdirectories = true, InternalBufferSize = 65536 };
    private int _dropped;
    private string? _error;
    public int Dropped => Volatile.Read(ref _dropped);
    public string? Error => Volatile.Read(ref _error);
    public bool Running => _watcher.EnableRaisingEvents;

    public ActivityMonitor()
    {
        _watcher.Created += Add;
        _watcher.Deleted += Add;
        _watcher.Changed += Add;
        _watcher.Renamed += Add;
        _watcher.Error += (_, e) => Volatile.Write(ref _error, e.GetException().Message);
    }

    public void Start(string root)
    {
        _watcher.Path = root;
        _watcher.EnableRaisingEvents = true;
    }

    public void Pause() => _watcher.EnableRaisingEvents = false;

    private void Add(object sender, FileSystemEventArgs e)
    {
        if (!_queue.Writer.TryWrite(new(DateTime.Now, e.ChangeType.ToString(), e.FullPath, (e as RenamedEventArgs)?.OldFullPath)))
            Interlocked.Increment(ref _dropped);
    }

    public IEnumerable<ActivityRow> Drain(int limit)
    {
        while (limit-- > 0 && _queue.Reader.TryRead(out var row)) yield return row;
    }

    public void Clear()
    {
        foreach (var _ in Drain(Capacity)) { }
        Interlocked.Exchange(ref _dropped, 0);
        Volatile.Write(ref _error, null);
    }

    public void Dispose() => _watcher.Dispose();
}
