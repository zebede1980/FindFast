using System.Collections.Concurrent;
using FastFind.Core.Indexing;
using Xunit;

namespace FastFind.Core.Tests;

/// <summary>The watcher that keeps a folder-scan index up to date, run against a real temporary folder.</summary>
public sealed class WatcherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FastFind.WatcherTests." + Guid.NewGuid().ToString("N"));

    public WatcherTests() => Directory.CreateDirectory(Path.Combine(_root, "docs"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private string Write(string relative, int bytes = 10)
    {
        string path = Path.Combine(_root, relative);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private bool Has(VolumeIndex index, string relative)
    {
        string path = Path.Combine(_root, relative);
        index.Lock.EnterReadLock();
        try
        {
            int folder = index.FindDirectory(Path.GetDirectoryName(path)!);
            return folder >= 0 && index.FindChild(folder, Path.GetFileName(path)) >= 0;
        }
        finally { index.Lock.ExitReadLock(); }
    }

    private static bool Soon(Func<bool> condition) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(15));

    [Fact]
    public void ABatchNeverTakesAnEventItHasNoRoomFor()
    {
        var queue = new ConcurrentQueue<int>(Enumerable.Range(0, FileSystemWatcherMonitor.BatchLimit + 1));
        var batch = new List<int>();

        FileSystemWatcherMonitor.TakeBatch(queue, batch);
        Assert.Equal(FileSystemWatcherMonitor.BatchLimit, batch.Count);
        // The one that did not fit is still waiting, not thrown away.
        Assert.Single(queue);

        FileSystemWatcherMonitor.TakeBatch(queue, batch);
        Assert.Equal(new[] { FileSystemWatcherMonitor.BatchLimit }, batch);
    }

    [Fact]
    public void ChangesMadeWhileTheFoldersWereBeingReadReachTheNewIndex()
    {
        Write(@"docs\kept.txt");
        string doomed = Write(@"docs\doomed.txt");
        string oldName = Write(@"docs\old-name.txt");

        using var monitor = new FileSystemWatcherMonitor(_root);
        monitor.Listen();
        var index = DirectoryWalkIndexer.Build(_root);

        // All of this happens in a folder the scan has already read, before anything is applying changes to the index.
        Write(@"docs\late.txt");
        Directory.CreateDirectory(Path.Combine(_root, @"docs\new"));
        Write(@"docs\new\inside.txt");
        File.Delete(doomed);
        File.Move(oldName, Path.Combine(_root, @"docs\new-name.txt"));
        Thread.Sleep(500); // let Windows hand the events over, so they are waiting rather than arriving live

        index.Lock.EnterWriteLock();
        try { index.EnableChildLookup(); } finally { index.Lock.ExitWriteLock(); }
        monitor.Attach(index);

        Assert.True(Soon(() => Has(index, @"docs\late.txt") && Has(index, @"docs\new\inside.txt") && Has(index, @"docs\new-name.txt")
                               && !Has(index, @"docs\doomed.txt") && !Has(index, @"docs\old-name.txt")));
        Assert.True(Has(index, @"docs\kept.txt"));
    }

    [Fact]
    public void AFolderRenamedAndItsOldNameUsedAgainBeforeTheScanIsNotMixedUp()
    {
        Directory.CreateDirectory(Path.Combine(_root, @"docs\a"));
        Write(@"docs\a\one.txt");
        using var monitor = new FileSystemWatcherMonitor(_root);
        monitor.Listen();

        // Before the scan reaches the folder: "a" becomes "b", and a new, unrelated "a" appears.
        Directory.Move(Path.Combine(_root, @"docs\a"), Path.Combine(_root, @"docs\b"));
        Directory.CreateDirectory(Path.Combine(_root, @"docs\a"));
        Write(@"docs\a\two.txt");
        Thread.Sleep(500);

        // The scan sees both folders as they now are. The waiting "a was renamed to b" is not about the "a" it found.
        var index = DirectoryWalkIndexer.Build(_root);
        index.Lock.EnterWriteLock();
        try { index.EnableChildLookup(); } finally { index.Lock.ExitWriteLock(); }
        monitor.Attach(index);

        // A later change shows the waiting events have all been dealt with.
        Write(@"docs\done.txt");
        Assert.True(Soon(() => Has(index, @"docs\done.txt")));
        Assert.True(Has(index, @"docs\b\one.txt"));
        Assert.True(Has(index, @"docs\a\two.txt"));
        Assert.False(Has(index, @"docs\b\two.txt"));
        Assert.False(Has(index, @"docs\a\one.txt"));
        Assert.Equal(6, index.LiveCount); // docs, a, b, one, two, done: nothing lost and nothing listed twice
    }

    [Fact]
    public void AFolderRenamedAfterTheScanReadItIsFoundUnderItsNewNameWithItsContents()
    {
        Directory.CreateDirectory(Path.Combine(_root, @"docs\a\deep"));
        Write(@"docs\a\one.txt");
        Write(@"docs\a\deep\two.txt");
        using var monitor = new FileSystemWatcherMonitor(_root);
        monitor.Listen();
        var index = DirectoryWalkIndexer.Build(_root);

        // After the scan read it, before anything is applying changes: a file is added inside, then the folder is renamed.
        Write(@"docs\a\three.txt");
        Directory.Move(Path.Combine(_root, @"docs\a"), Path.Combine(_root, @"docs\b"));
        Thread.Sleep(500);

        index.Lock.EnterWriteLock();
        try { index.EnableChildLookup(); } finally { index.Lock.ExitWriteLock(); }
        monitor.Attach(index);

        Assert.True(Soon(() => Has(index, @"docs\b\three.txt")));
        Assert.True(Has(index, @"docs\b\one.txt"));
        Assert.True(Has(index, @"docs\b\deep\two.txt"));
        Assert.False(Has(index, @"docs\a"));
        Assert.Equal(6, index.LiveCount); // docs, b, deep, one, two, three
    }

    [Fact]
    public void AFileSavedOverAnotherIsListedOnce()
    {
        Write(@"docs\report.txt", 10);
        using var monitor = new FileSystemWatcherMonitor(_root);
        monitor.Listen();
        var index = DirectoryWalkIndexer.Build(_root);
        index.Lock.EnterWriteLock();
        try { index.EnableChildLookup(); } finally { index.Lock.ExitWriteLock(); }
        monitor.Attach(index);
        Assert.Equal(2, index.LiveCount); // the folder and the file

        // How many programs save: write a new copy beside the file, then rename it over the original.
        string draft = Write(@"docs\report.tmp", 25);
        Assert.True(Soon(() => Has(index, @"docs\report.tmp")));
        File.Move(draft, Path.Combine(_root, @"docs\report.txt"), overwrite: true);

        Assert.True(Soon(() => !Has(index, @"docs\report.tmp") && index.LiveCount == 2));
        Assert.True(Has(index, @"docs\report.txt"));
    }
}
