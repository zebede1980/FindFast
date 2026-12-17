using System.IO;
using FastFind.App.Services;
using FastFind.Core.Api;
using FastFind.Core.Usage;
using Xunit;

namespace FastFind.App.Tests;

public sealed class AnalysisTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FastFindAnalysis").FullName;
    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void AnalysisViewLoadsAndLaysOut() => Ui.Run(() =>
    {
        var view = new FastFind.App.Views.AnalysisWindow(null, "Test", "Sample folder");
        var content = (System.Windows.Controls.DockPanel)view.Content;
        content.Measure(new System.Windows.Size(990, 640));
        content.Arrange(new System.Windows.Rect(0, 0, 990, 640));
        Assert.Equal("Sample folder", ((System.Windows.Controls.TextBlock)view.FindName("Scope")).Text);
        Assert.True(((System.Windows.Controls.DataGrid)view.FindName("Grid")).ActualHeight > 200);
        view.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public async Task MonitorDetectsNestedCreationAndRename()
    {
        string folder = Folder("sub");
        using var monitor = new ActivityMonitor();
        monitor.Start(_root);
        string a = Path.Combine(folder, "a"), b = Path.Combine(folder, "b");
        File.WriteAllText(a, "data");
        File.Move(a, b);
        var events = new List<ActivityRow>();
        await Ui.WaitFor(() =>
        {
            events.AddRange(monitor.Drain(100));
            return events.Any(e => e.Path == b && e.Previous == a);
        }, "nested rename");
        Assert.Contains(events, e => e.Path == a && e.Action == "Created");
        monitor.Pause();
        Assert.False(monitor.Running);
        monitor.Clear();
        Assert.Empty(monitor.Drain(10));
    }

    [Fact]
    public void ComparisonDistinguishesEqualMetadataFromVerifiedContent()
    {
        string left = Folder("left"), right = Folder("right");
        string a = Path.Combine(left, "a.txt"), b = Path.Combine(right, "a.txt");
        File.WriteAllText(a, "abcd");
        File.WriteAllText(b, "abce");
        File.SetLastWriteTimeUtc(b, File.GetLastWriteTimeUtc(a));
        File.WriteAllText(Path.Combine(Folder(@"left\sub"), "only.txt"), "x");
        Directory.CreateDirectory(Path.Combine(right, "sub"));
        var shallow = FolderComparison.Compare(left, right, false, false, default).ToList();
        Assert.Equal("Same metadata", shallow.Single(x => x.Relative == "a.txt").Status);
        Assert.DoesNotContain(shallow, x => x.Relative.EndsWith("only.txt"));
        var full = FolderComparison.Compare(left, right, true, true, default).ToList();
        Assert.Contains(full, x => x.Status == "Different content");
        Assert.Contains(full, x => x.Status == "Left only" && x.Relative == @"sub\only.txt");
    }

    [Fact]
    public async Task TextSearchHonoursFiltersAndFindsSplitMatches()
    {
        var path = Path.Combine(_root, "test.txt");
        File.WriteAllText(path, "first\n" + new string('x', 16376) + "Needle\nnext");
        File.WriteAllText(Path.Combine(_root, "other.csv"), "needle");
        using var results = await TextSearch.Candidates(new StubIndex(), new SearchRequest { Text = "ext:txt" }, _root, false, default);
        Assert.True(TextSearch.Eligible(Assert.Single(results.GetRows(0, 10))));
        var match = TextSearch.First(path, "needle", false, default);
        Assert.Equal(2, match!.Line);
        Assert.Contains("Needle", match.Excerpt);
        Assert.Null(TextSearch.First(path, "needle", true, default));
        Assert.False(TextSearch.Eligible(new("test.txt", _root, 1, 0, 0, FileAttributes.Offline)));
        Assert.Throws<OperationCanceledException>(() => TextSearch.First(path, "needle", true, new(true)));
    }

    [Fact]
    public void DailyBaselineSurvivesRefreshAndTracksGrowthAndRemoval()
    {
        string root = Folder("data"), cache = Folder("history");
        var path = Path.Combine(Folder(@"data\one"), "a");
        File.WriteAllText(path, "x");
        string gone = Folder(@"data\gone");
        var day = DateTime.Today;
        var first = new DiskHistory(cache, SizeTreeLoader.FromDisk(root));
        var baseline = Assert.Single(first.Record(day, default));
        Directory.Delete(gone);
        File.AppendAllText(path, "123");
        var next = new DiskHistory(cache, SizeTreeLoader.FromDisk(root));
        Assert.Equal(baseline, Assert.Single(next.Record(day, default)));
        var changes = next.Compare(baseline, default);
        Assert.Contains(changes, c => c.Delta == 3 && c.Path == root);
        Assert.Contains(changes, c => c.Path == gone && c.State == "Removed");
        Assert.Equal(2, next.Record(day.AddDays(1), default).Length);
    }

    [Fact]
    public async Task RenameUndoRefusesChangesAndCollisions()
    {
        var service = new FileOperationService(Path.Combine(_root, "records"));
        string first = Path.Combine(_root, "first"), second = Path.Combine(_root, "second");
        Assert.Null(service.Create(_root, "first", false));
        Assert.Null(service.Rename(first, "second"));
        var id = service.LastRename!.Id;
        File.WriteAllText(first, "keep");
        Assert.NotNull(await service.UndoAsync(id));
        Assert.Equal("keep", File.ReadAllText(first));
        File.Delete(first);
        Assert.Null(await service.UndoAsync(id));
        Assert.True(File.Exists(first));
        Assert.Null(service.Rename(first, "second"));
        File.SetLastWriteTimeUtc(second, DateTime.UtcNow.AddDays(-1));
        Assert.NotNull(await service.UndoAsync(service.LastRename!.Id));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void BulkRenameCompletesChildrenBeforeMovingTheirParent()
    {
        string parent = Folder("before");
        string child = Path.Combine(parent, "old.txt");
        File.WriteAllText(child, "sample");
        var result = new FileOperationService(Path.Combine(_root, "records")).RenameMany([new(parent, "after", true), new(child, "new.txt", false)]);
        Assert.Empty(result.Errors);
        Assert.Equal("sample", File.ReadAllText(Path.Combine(_root, "after", "new.txt")));
    }

    [Fact]
    public async Task ShellCancellationAndBulkSwap()
    {
        var service = new FileOperationService(Path.Combine(_root, "records"));
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b");
        File.WriteAllText(a, "A");
        File.WriteAllText(b, "B");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(
            new(FileOperations.Kind.Copy, [a], _root), ct: new(true)));
        var result = service.RenameMany([new(a, "b", false), new(b, "a", false)]);
        Assert.Empty(result.Errors);
        Assert.Equal("B", File.ReadAllText(a));
        Assert.Equal("A", File.ReadAllText(b));
    }
}
