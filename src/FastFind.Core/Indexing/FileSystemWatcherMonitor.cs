using System.Collections.Concurrent;

namespace FastFind.Core.Indexing;

/// <summary>
/// Keeps a directory-walk index fresh using FileSystemWatcher. Events are coalesced and applied in batches.
/// Listening and applying are separate steps so that listening can start before the folders are read: reading a
/// big drive takes minutes, and whatever changes meanwhile waits here and is applied once the index exists, instead
/// of being in neither the scan nor the watcher's events.
/// </summary>
public sealed class FileSystemWatcherMonitor : IDisposable
{
    /// <summary>The most events applied in one go, so that searches are not kept waiting behind a long run of changes.</summary>
    internal const int BatchLimit = 5000;

    private readonly string _root;
    private readonly FileSystemWatcher _watcher;
    private readonly ConcurrentQueue<FileSystemEventArgs> _queue = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private VolumeIndex? _index;

    public event Action<VolumeIndex>? Changed;
    /// <summary>Windows dropped events (too many at once), so the index can no longer be trusted and must be read again.</summary>
    public event Action<string>? RebuildRequired;
    public event Action<string>? Log;

    public FileSystemWatcherMonitor(string root)
    {
        _root = root;
        _watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size |
                           NotifyFilters.LastWrite | NotifyFilters.Attributes | NotifyFilters.CreationTime,
        };
        _watcher.Created += (_, e) => _queue.Enqueue(e);
        _watcher.Deleted += (_, e) => _queue.Enqueue(e);
        _watcher.Renamed += (_, e) => _queue.Enqueue(e);
        _watcher.Changed += (_, e) => _queue.Enqueue(e);
        _watcher.Error += (_, e) => RebuildRequired?.Invoke($"Watcher buffer overflowed on {_root}: {e.GetException().Message}");
        _thread = new Thread(Run) { IsBackground = true, Name = $"FSW {root}" };
    }

    /// <summary>Starts collecting changes. Nothing is applied until <see cref="Attach"/> says which index they belong to.</summary>
    public void Listen() => _watcher.EnableRaisingEvents = true;

    /// <summary>
    /// Gives the monitor its index and starts keeping it up to date. Changes collected since <see cref="Listen"/> come
    /// first: each path they mention is checked against the disk. After that, changes are applied as they happen.
    /// The index needs its child lookup (<see cref="VolumeIndex.EnableChildLookup"/>).
    /// </summary>
    public void Attach(VolumeIndex index)
    {
        _index = index;
        _thread.Start();
    }

    private void Run()
    {
        CancellationToken ct;
        try { ct = _cts.Token; }
        catch (ObjectDisposedException) { return; } // disposed before it was ever attached
        var batch = new List<FileSystemEventArgs>();
        // Events that were already waiting when the index arrived. They are not replayed as they happened, because
        // nobody knows where in that sequence the scan read each folder: see Reconcile.
        int waiting = -1;
        HashSet<int>? reread = null;
        while (!ct.IsCancellationRequested)
        {
            if (ct.WaitHandle.WaitOne(300)) return;
            if (waiting < 0)
            {
                waiting = _queue.Count;
                if (waiting > 0) reread = new HashSet<int>();
            }
            if (_queue.IsEmpty) continue;
            TakeBatch(_queue, batch);
            int catchUp = Math.Min(waiting, batch.Count);
            waiting -= catchUp;
            int applied = 0;
            try { applied = Apply(_index!, batch, catchUp, reread, ct); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log?.Invoke($"Watcher apply failed on {_root}: {ex.Message}"); }
            if (waiting == 0) reread = null;
            if (applied > 0) Changed?.Invoke(_index!);
        }
    }

    /// <summary>
    /// Moves the next events from the queue into <paramref name="batch"/>, up to <see cref="BatchLimit"/>. The limit is
    /// checked before taking each one: an event taken off the queue and then found not to fit would be lost.
    /// </summary>
    internal static void TakeBatch<T>(ConcurrentQueue<T> queue, List<T> batch)
    {
        batch.Clear();
        while (batch.Count < BatchLimit && queue.TryDequeue(out var e)) batch.Add(e);
    }

    /// <param name="catchUp">How many events at the front of the batch were collected before the index existed.</param>
    /// <param name="reread">Folders read from disk while catching up, which are therefore as the disk is now.</param>
    private static int Apply(VolumeIndex index, List<FileSystemEventArgs> batch, int catchUp, HashSet<int>? reread, CancellationToken ct)
    {
        int applied = 0;
        index.Lock.EnterWriteLock();
        try
        {
            for (int n = 0; n < batch.Count; n++)
            {
                var e = batch[n];
                if (n < catchUp && reread != null)
                {
                    // A rename is treated as something leaving both names: whatever the index has under either is suspect.
                    bool gone = e.ChangeType is WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed;
                    bool changed = e is RenamedEventArgs renamed && Reconcile(index, renamed.OldFullPath, gone: true, reread, ct);
                    changed |= Reconcile(index, e.FullPath, gone, reread, ct);
                    if (changed) applied++;
                    continue;
                }
                switch (e.ChangeType)
                {
                    case WatcherChangeTypes.Created:
                        if (Locate(index, e.FullPath, out int parent, out int existing) && existing < 0 && Stat(e.FullPath) is { } s)
                        {
                            index.Add(0, Path.GetFileName(e.FullPath), parent, s.Attributes, s.Size, s.Modified, s.Created);
                            applied++;
                        }
                        break;
                    case WatcherChangeTypes.Deleted:
                        if (Locate(index, e.FullPath, out _, out existing) && existing >= 0)
                        {
                            index.RemoveSubtree(existing);
                            applied++;
                        }
                        break;
                    case WatcherChangeTypes.Renamed when e is RenamedEventArgs r:
                        if (Locate(index, r.OldFullPath, out _, out existing) && existing >= 0 && Locate(index, r.FullPath, out int newParent, out int replaced))
                        {
                            // Renamed over something else (how many programs save a file): the entry already under the
                            // new name is the one that is gone. Safe here because these events are applied in the order
                            // they happened, to an index that was complete before the first of them.
                            if (replaced >= 0 && replaced != existing) index.RemoveSubtree(replaced);
                            index.Rename(existing, Path.GetFileName(r.FullPath), newParent);
                            applied++;
                        }
                        break;
                    case WatcherChangeTypes.Changed:
                        if (Locate(index, e.FullPath, out _, out existing) && existing >= 0 && !index.IsDirectory(existing) && Stat(e.FullPath) is { } u)
                        {
                            index.Update(existing, u.Size, u.Modified, u.Created, u.Attributes);
                            applied++;
                        }
                        break;
                }
            }
        }
        finally
        {
            index.Lock.ExitWriteLock();
        }
        return applied;
    }

    /// <summary>
    /// Makes the index agree with the disk about one path, for an event that was collected while the folders were
    /// still being read. Such an event cannot be applied as "this was renamed to that": the scan may have read the
    /// folder before the change or after it, and other things may have happened to the same names since (a folder
    /// renamed and its old name used again, say), so the entry the index holds under a name is not necessarily the
    /// thing the event was about. What is certain is that the path was touched, and the disk says how it ended up.
    /// </summary>
    /// <param name="gone">
    /// Something left this path (deleted or renamed), so an entry the index holds here may be what left, with its
    /// contents: it is dropped and whatever is there now is read afresh. Otherwise an entry already here is kept.
    /// </param>
    private static bool Reconcile(VolumeIndex index, string path, bool gone, HashSet<int> reread, CancellationToken ct)
    {
        if (!Locate(index, path, out int parent, out int existing)) return false;
        // Read from disk a moment ago, after every one of these events had happened: nothing more to learn.
        if (existing >= 0 && reread.Contains(existing)) return false;

        var now = Stat(path);
        bool isFolder = now is { } stat && (stat.Attributes & FileAttributes.Directory) != 0;
        bool changed = false;
        if (existing >= 0 && (now == null || gone || index.IsDirectory(existing) != isFolder))
        {
            index.RemoveSubtree(existing);
            existing = -1;
            changed = true;
        }
        if (now is not { } s) return changed;
        if (existing >= 0)
        {
            // A folder that is still there keeps what the scan found in it; changes inside it have events of their own.
            if (isFolder) return changed;
            index.Update(existing, s.Size, s.Modified, s.Created, s.Attributes);
            return true;
        }
        int added = index.Add(0, Path.GetFileName(path), parent, s.Attributes, s.Size, s.Modified, s.Created);
        if (isFolder)
        {
            reread.Add(added);
            // Like the scan, never through a link: what is behind it is indexed where it really lives.
            if ((s.Attributes & FileAttributes.ReparsePoint) == 0) DirectoryWalkIndexer.AddContents(index, added, path, reread, ct);
        }
        return true;
    }

    private static bool Locate(VolumeIndex index, string fullPath, out int parent, out int existing)
    {
        existing = -1;
        string? dir = Path.GetDirectoryName(fullPath);
        parent = dir == null ? -1 : index.FindDirectory(dir);
        if (parent < 0) return false;
        existing = index.FindChild(parent, Path.GetFileName(fullPath));
        return true;
    }

    private static (FileAttributes Attributes, long Size, long Modified, long Created)? Stat(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists) return (fi.Attributes, fi.Length, fi.LastWriteTimeUtc.ToFileTimeUtc(), fi.CreationTimeUtc.ToFileTimeUtc());
            var di = new DirectoryInfo(path);
            if (di.Exists) return (di.Attributes, 0, di.LastWriteTimeUtc.ToFileTimeUtc(), di.CreationTimeUtc.ToFileTimeUtc());
        }
        catch (Exception) { }
        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        if (_thread.IsAlive) _thread.Join(2000);
        _cts.Dispose();
    }
}
