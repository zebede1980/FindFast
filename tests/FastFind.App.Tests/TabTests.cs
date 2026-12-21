using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using FastFind.App.Services;
using FastFind.App.ViewModels;
using FastFind.Core.Api;
using FastFind.Core.Indexing;
using Xunit;

namespace FastFind.App.Tests;

/// <summary>Runs a test body on an STA thread with a live dispatcher, which is what the view models expect to be created on.</summary>
internal static class Ui
{
    public static void Run(Func<Task> body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var frame = new DispatcherFrame();
            Task task;
            try { task = body(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); return; }
            task.ContinueWith(t =>
            {
                if (t.Exception != null) failure = ExceptionDispatchInfo.Capture(t.Exception.GetBaseException());
                frame.Continue = false;
            }, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    public static async Task WaitFor(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for: " + what);
            await Task.Delay(25);
        }
    }
}

/// <summary>An index that covers nothing (so tabs use the live file system) but can hand out folder sizes.</summary>
internal sealed class StubIndex : IIndexService
{
    public Dictionary<string, long> Sizes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Searches;

    public bool IsRemote => false;
    public bool IsElevated => false;
    public IReadOnlyList<VolumeInfo> Volumes { get; init; } = Array.Empty<VolumeInfo>();
    public event Action? VolumesChanged { add { } remove { } }
    public event Action? IndexChanged { add { } remove { } }

    public Task<IResultSet> SearchAsync(SearchRequest request, CancellationToken ct = default)
    {
        Searches++;
        return Task.FromResult<IResultSet>(EmptyResultSet.Instance);
    }

    public Task<IReadOnlyDictionary<string, long>> GetFolderSizesAsync(string folder, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<string, long>>(Sizes);

    public void Configure(IndexSettings settings) { }
    public void Rebuild(string? root) { }
    public void RefreshVolumes() { }
    public void Dispose() { }
}

public sealed class TabTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FastFindAppTests_" + Guid.NewGuid().ToString("N"));

    public TabTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Docs", "Old"));
        Directory.CreateDirectory(Path.Combine(_root, "Empty"));
        File.WriteAllText(Path.Combine(_root, "readme.md"), "hello");
        File.WriteAllText(Path.Combine(_root, "Notes.txt"), "some notes");
        File.WriteAllText(Path.Combine(_root, "Docs", "plan.txt"), "plan");
        File.WriteAllText(Path.Combine(_root, "Docs", "Old", "archive.txt"), "old");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private static string[] Names(FileTabViewModel tab) => tab.Results.Select(r => r.Name).ToArray();

    private static FileTabViewModel Open(IIndexService index, string location)
    {
        // Name order regardless of what the developer's own settings say.
        App.Settings.SortField = "Name";
        App.Settings.SortDescending = false;
        App.Settings.HideHiddenSystemByDefault = false;
        var tab = new FileTabViewModel(index, location) { IsSelectedTab = true };
        tab.Start();
        return tab;
    }

    [Fact]
    public void FolderTabListsLiveContentsFoldersFirstAndFilters() => Ui.Run(async () =>
    {
        using var tab = Open(new StubIndex(), _root);
        await Ui.WaitFor(() => tab.Results.Count == 4, "the folder to load");
        Assert.Equal(new[] { "Docs", "Empty", "Notes.txt", "readme.md" }, Names(tab));
        Assert.Equal(ViewMode.Folder, tab.Mode);
        Assert.False(tab.ShowPathColumn);
        Assert.Equal(Path.GetFileName(_root), tab.Title);
        Assert.StartsWith("4 items", tab.StatusText);

        tab.QueryText = "ext:txt";
        await Ui.WaitFor(() => tab.Results.Count == 1, "the filter to apply");
        Assert.Equal("Notes.txt", tab.Results[0].Name);
        Assert.StartsWith("1 of 4 items", tab.StatusText);

        tab.QueryText = "nothing-matches-this";
        await Ui.WaitFor(() => tab.Results.Count == 0, "the filter to exclude everything");
        Assert.Equal("No matches in this folder", tab.EmptyText);
    });

    [Fact]
    public void NavigationKeepsHistoryAndReselectsTheFolderYouCameFrom() => Ui.Run(async () =>
    {
        using var tab = Open(new StubIndex(), _root);
        await Ui.WaitFor(() => tab.Results.Count == 4, "the folder to load");
        Assert.False(tab.CanGoBack);

        tab.QueryText = "Docs";
        Assert.True(tab.Navigate(Path.Combine(_root, "Docs")));
        await Ui.WaitFor(() => tab.Results.Count == 2 && tab.Location.EndsWith("Docs"), "Docs to load");
        Assert.Equal("", tab.QueryText); // a filter belongs to the folder it was typed in
        Assert.Equal(new[] { "Old", "plan.txt" }, Names(tab));
        Assert.True(tab.CanGoBack);
        Assert.True(tab.CanGoUp);
        Assert.Equal("Docs", tab.Breadcrumbs[^1].Name);

        tab.GoUp();
        await Ui.WaitFor(() => tab.Results.Count == 4, "the parent to load");
        Assert.Equal("Docs", tab.PendingSelectName); // the view selects the folder just left

        tab.GoBack();
        await Ui.WaitFor(() => tab.Location.EndsWith("Docs") && tab.Results.Count == 2, "back to Docs");
        Assert.True(tab.CanGoForward);
        tab.GoForward();
        await Ui.WaitFor(() => tab.Location == _root && tab.Results.Count == 4, "forward to the root");

        Assert.False(tab.Navigate("not a path"));
        Assert.Equal(_root, tab.Location);
    });

    /// <summary>
    /// A grid keeps its current row when it is handed another folder's list, so the file pane only acts on that row
    /// while the grid still lists it. This is the check it relies on: without it, a right-click or Delete in the folder
    /// just opened reached back to the row last clicked in the folder before.
    /// </summary>
    [Fact]
    public void TheRowClickedInOneFolderIsNotARowOfTheNext() => Ui.Run(async () =>
    {
        using var tab = Open(new StubIndex(), _root);
        await Ui.WaitFor(() => tab.Results.Count == 4, "the folder to load");
        var grid = new System.Windows.Controls.DataGrid { ItemsSource = tab.Results };
        var docs = tab.Results[0];
        grid.CurrentItem = docs;
        Assert.True(grid.Items.Contains(docs));

        Assert.True(tab.Navigate(docs.FullPath));
        await Ui.WaitFor(() => tab.Results.Count == 2 && tab.Location.EndsWith("Docs"), "Docs to load");
        grid.ItemsSource = tab.Results;

        Assert.Same(docs, grid.CurrentItem); // the grid has not let go of it
        Assert.False(grid.Items.Contains(docs)); // though the row in its place is now "Old"
        Assert.True(grid.Items.Contains(tab.Results[0]));
    });

    [Fact]
    public void SubfoldersFallsBackToALiveScanWhenTheFolderIsNotIndexed() => Ui.Run(async () =>
    {
        var index = new StubIndex();
        using var tab = Open(index, _root);
        await Ui.WaitFor(() => tab.Results.Count == 4, "the folder to load");

        tab.Recursive = true;
        await Ui.WaitFor(() => tab.Results.Count == 7, "the whole tree");
        Assert.Equal(ViewMode.Subtree, tab.Mode);
        Assert.True(tab.ShowPathColumn);
        Assert.Contains("archive.txt", Names(tab));
        Assert.Contains("scanned live", tab.StatusText);
        Assert.Equal(0, index.Searches); // nothing was asked of an index that does not cover the folder

        tab.QueryText = "ext:txt";
        await Ui.WaitFor(() => tab.Results.Count == 3, "the query over the tree");
        Assert.Equal(Path.Combine(_root, "Docs", "Old"), tab.Results.First(r => r.Name == "archive.txt").Directory);
    });

    [Fact]
    public void FolderRefreshesWhenFilesChangeOnDisk() => Ui.Run(async () =>
    {
        using var tab = Open(new StubIndex(), _root);
        await Ui.WaitFor(() => tab.Results.Count == 4, "the folder to load");
        await Task.Delay(400); // the watcher is attached just after the first load

        File.WriteAllText(Path.Combine(_root, "added.txt"), "x");
        await Ui.WaitFor(() => Names(tab).Contains("added.txt"), "the new file to appear");

        File.Delete(Path.Combine(_root, "added.txt"));
        await Ui.WaitFor(() => !Names(tab).Contains("added.txt"), "the deleted file to go");
    });

    [Fact]
    public void SizeUpdatesKeepTheListAndSelectedRowAlive() => Ui.Run(async () =>
    {
        var index = new StubIndex { Sizes = { ["Docs"] = 100 } };
        using var tab = Open(index, _root);
        await Ui.WaitFor(() => tab.Results.Count == 4 && tab.Results[0].Size == 100, "initial sizes");
        var rows = tab.Results;
        var docs = rows[0];
        var list = new System.Windows.Controls.ListBox { ItemsSource = rows, SelectedItem = docs };
        var changes = new List<string?>();
        docs.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        int replacements = 0;
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(tab.Results)) replacements++;
        };
        index.Sizes["Docs"] = 200;
        tab.OnIndexChanged();
        await Ui.WaitFor(() => tab.Results[0].Size == 200, "updated sizes");
        Assert.Contains(nameof(FileRow.SizeText), changes);
        Assert.Same(rows, tab.Results);
        Assert.Same(docs, tab.Results[0]);
        Assert.Same(docs, list.SelectedItem);
        Assert.Equal(0, replacements);
    });

    [Fact]
    public void ReloadUpdatesFileMetadataButReplacesRenamedRows() => Ui.Run(async () =>
    {
        using var tab = Open(new StubIndex(), _root);
        await Ui.WaitFor(() => tab.Results.Count == 4, "the folder to load");
        var original = tab.Results;
        var notes = original[2];
        File.AppendAllText(notes.FullPath, " additional text");
        tab.Reload();
        await Ui.WaitFor(() => tab.Results[2].Size > 10, "the new file size");
        Assert.Same(original, tab.Results);
        Assert.Same(notes, tab.Results[2]);
        File.Move(notes.FullPath, Path.Combine(_root, "new.txt"));
        tab.Reload();
        await Ui.WaitFor(() => Names(tab).Contains("new.txt"), "the rename");
        Assert.NotSame(original, tab.Results);
        Assert.DoesNotContain("Notes.txt", Names(tab));
    });

    [Fact]
    public void FolderSizesFromTheIndexFillInAndSort() => Ui.Run(async () =>
    {
        var index = new StubIndex { Sizes = { ["Docs"] = 5_000_000, ["Empty"] = 0 } };
        using var tab = Open(index, _root);
        await Ui.WaitFor(() => tab.Results.Count == 4 && tab.Results[0].Size == 5_000_000, "folder sizes to arrive");
        Assert.Equal("Docs", tab.Results[0].Name);
        Assert.Equal("", tab.Results[1].SizeText); // an empty folder shows nothing rather than "0 B"

        tab.SetSort(FastFind.Core.Search.SortField.Size, descending: true);
        await Ui.WaitFor(() => tab.Results.Count == 4 && tab.Results[0].Name == "Docs" && tab.Results[2].Name == "Notes.txt", "the size sort");
    });

    [Fact]
    public void UnreadableFolderExplainsItself() => Ui.Run(async () =>
    {
        using var tab = Open(new StubIndex(), Path.Combine(_root, "does-not-exist"));
        await Ui.WaitFor(() => tab.HasError, "the error");
        Assert.Equal(0, tab.Results.Count);
        Assert.Contains("no longer exists", tab.EmptyText);
    });

    [Fact]
    public void EverywhereTabSearchesTheIndex() => Ui.Run(async () =>
    {
        var index = new StubIndex();
        using var tab = Open(index, "");
        await Ui.WaitFor(() => index.Searches > 0, "the index to be asked");
        Assert.True(tab.IsEverywhere);
        Assert.Equal("Everywhere", tab.Title);
        Assert.False(tab.CanCreate);
        Assert.False(tab.CanPaste);
        tab.Recursive = true;
        Assert.False(tab.Recursive); // meaningless without a folder
    });
}

public sealed class FileServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FastFindAppTests_" + Guid.NewGuid().ToString("N"));

    public FileServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    [Fact]
    public void RestartArgumentIsTakenOutOfTheCommandLine()
    {
        // "--wait-for <pid>" is how a restarting instance tells its replacement to wait; it must not be mistaken for a folder to open.
        var args = new List<string> { "--wait-for", "4242", @"C:\Windows" };
        Assert.Equal(4242, FastFind.App.App.TakeWaitForPid(args));
        Assert.Equal(new[] { @"C:\Windows" }, args);

        args = new List<string> { @"C:\Windows" };
        Assert.Null(FastFind.App.App.TakeWaitForPid(args));
        Assert.Single(args);

        args = new List<string> { "--wait-for" }; // malformed: dropped, nothing to wait for
        Assert.Null(FastFind.App.App.TakeWaitForPid(args));
        Assert.Empty(args);
    }

    [Fact]
    public void DraggedFilesUseTheShellsDataObject() => Ui.Run(() =>
    {
        // Two files in different folders, as a search result would give.
        Directory.CreateDirectory(Path.Combine(_root, "one"));
        Directory.CreateDirectory(Path.Combine(_root, "two"));
        string a = Path.Combine(_root, "one", "a.txt"), b = Path.Combine(_root, "two", "b.txt");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");

        var data = ShellDataObject.ForDrag(new[] { a, b });
        var dropped = Assert.IsType<string[]>(data.GetData(System.Windows.DataFormats.FileDrop));
        Assert.Equal(new[] { "a.txt", "b.txt" }, dropped.Select(Path.GetFileName).Order());
        Assert.All(dropped, p => Assert.True(File.Exists(p)));
        Assert.True(data.GetDataPresent("Shell IDList Array")); // what Explorer's own drags carry
        Assert.False(data.GetDataPresent(System.Windows.DataFormats.UnicodeText)); // text alongside files confuses Teams
        Assert.False(data.GetDataPresent(System.Windows.DataFormats.Text));

        // A file that has gone since it was listed still drags, as a plain file list.
        string missing = Path.Combine(_root, "gone.txt");
        var plain = ShellDataObject.ForDrag(new[] { a, missing });
        Assert.Equal(new[] { a, missing }, Assert.IsType<string[]>(plain.GetData(System.Windows.DataFormats.FileDrop)));
        Assert.False(plain.GetDataPresent(System.Windows.DataFormats.UnicodeText));
        return Task.CompletedTask;
    });

    [Fact]
    public void UniqueNameAvoidsExistingFilesAndFolders()
    {
        Assert.Equal("New folder", FileOperations.UniqueName(_root, "New folder"));
        Directory.CreateDirectory(Path.Combine(_root, "New folder"));
        Assert.Equal("New folder (2)", FileOperations.UniqueName(_root, "New folder"));
        File.WriteAllText(Path.Combine(_root, "New file.txt"), "");
        File.WriteAllText(Path.Combine(_root, "New file (2).txt"), "");
        Assert.Equal("New file (3).txt", FileOperations.UniqueName(_root, "New file", ".txt"));
    }

    [Fact]
    public void CreateFolderAndFileValidateNames()
    {
        Assert.NotNull(FileOperations.CreateFolder(_root, "Reports", out string? error));
        Assert.Null(error);
        Assert.Null(FileOperations.CreateFolder(_root, "Reports", out error));
        Assert.Contains("already exists", error);
        Assert.Null(FileOperations.CreateFolder(_root, "a:b", out error));
        Assert.NotNull(error);
        Assert.Null(FileOperations.CreateFile(_root, "trailing. ", out error));
        Assert.NotNull(error);
        string? file = FileOperations.CreateFile(_root, "notes.txt", out error);
        Assert.True(File.Exists(file));
        Assert.Null(FileOperations.CreateFile(_root, "notes.txt", out error)); // never overwrites
    }

    [Fact]
    public void ZipRoundTripKeepsFoldersAndEmptyFolders()
    {
        string source = Path.Combine(_root, "Project");
        Directory.CreateDirectory(Path.Combine(source, "src"));
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        File.WriteAllText(Path.Combine(source, "readme.md"), "read me");
        File.WriteAllText(Path.Combine(source, "src", "a.cs"), "class A {}");
        File.WriteAllText(Path.Combine(_root, "loose.txt"), "loose");

        string zip = ZipOps.Compress(new[] { source }, _root);
        Assert.Equal(Path.Combine(_root, "Project.zip"), zip);
        Assert.False(File.Exists(zip + ".partial"));
        // A second archive of the same thing gets a new name instead of overwriting.
        Assert.Equal(Path.Combine(_root, "Project (2).zip"), ZipOps.Compress(new[] { source }, _root));

        string extracted = ZipOps.Extract(zip);
        Assert.Equal(Path.Combine(_root, "Project (2)"), extracted); // "Project" already exists beside the archive
        Assert.Equal("read me", File.ReadAllText(Path.Combine(extracted, "Project", "readme.md")));
        Assert.Equal("class A {}", File.ReadAllText(Path.Combine(extracted, "Project", "src", "a.cs")));
        Assert.True(Directory.Exists(Path.Combine(extracted, "Project", "empty")));

        // Several items: the archive is named after the folder they are in.
        string multi = ZipOps.Compress(new[] { source, Path.Combine(_root, "loose.txt") }, _root);
        Assert.Equal(Path.GetFileName(_root) + ".zip", Path.GetFileName(multi));
    }

    [Fact]
    public void ExportWritesCsvForAllRowsOrASelection()
    {
        var index = VolumeIndex.CreateEmpty(@"C:\", IndexMode.DirectoryWalk);
        long when = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToFileTimeUtc();
        int docs = index.Add(0, "Docs", index.RootIndex, FileAttributes.Directory, 0, when, when);
        index.Add(0, "a, b.txt", docs, FileAttributes.Normal, 12, when, when);
        index.Add(0, "c.pdf", docs, FileAttributes.Normal, 3456, when, when);
        using var set = new LocalResultSet(FastFind.Core.Search.SearchEngine.Search(new[] { index }, FastFind.Core.Search.QueryParser.Parse("")));

        string csv = Path.Combine(_root, "all.csv");
        Assert.Equal(3, ResultExporter.Export(set, null, csv));
        var lines = File.ReadAllLines(csv);
        Assert.Equal("Name,Path,Full Path,Size,Date Modified,Date Created,Type", lines[0]);
        Assert.StartsWith("\"a, b.txt\",C:\\Docs,\"C:\\Docs\\a, b.txt\",12,", lines[1]); // commas are quoted
        Assert.EndsWith(",PDF", lines[2]);
        Assert.EndsWith(",Folder", lines[3]);

        string txt = Path.Combine(_root, "some.txt");
        Assert.Equal(2, ResultExporter.Export(set, new[] { 0, 2 }, txt));
        Assert.Equal(new[] { @"C:\Docs\a, b.txt", @"C:\Docs" }, File.ReadAllLines(txt));
    }

    [Fact]
    public void ShortcutTargetIsOnlyReportedForFolders()
    {
        Assert.Null(ShellLinks.FolderTarget(Path.Combine(_root, "plain.txt")));
        Assert.Null(ShellLinks.FolderTarget(Path.Combine(_root, "missing.lnk")));
    }
}

public sealed class OtherPaneTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FastFindAppTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _docs, _old, _empty;

    public OtherPaneTests()
    {
        _docs = Path.Combine(_root, "Docs");
        _old = Path.Combine(_docs, "Old");
        _empty = Path.Combine(_root, "Empty");
        Directory.CreateDirectory(_old);
        Directory.CreateDirectory(_empty);
        File.WriteAllText(Path.Combine(_docs, "plan.txt"), "plan");
    }

    public void Dispose()
    {
        App.Settings.Session = null;
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private MainViewModel Start(bool dualPane)
    {
        App.Settings.SortField = "Name";
        App.Settings.SortDescending = false;
        App.Settings.DualPane = dualPane;
        App.Settings.Session = new SessionState
        {
            Left = { new TabState { Location = _root } },
            Right = { new TabState { Location = _empty } },
        };
        // The index host is never started: folder views read the file system and need no index.
        return new MainViewModel(new IndexHost(new IndexSettings()), Dispatcher.CurrentDispatcher);
    }

    [Fact]
    public void ClosingOnlyTheLastRightTabCollapsesThePaneAndCanBeUndone() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var left = main.Left.SelectedTab;
        main.ActivePane = main.Right;
        var extra = main.Right.AddTab(_docs);
        main.Right.CloseTab(extra);
        Assert.True(main.IsDualPane);
        main.Right.CloseTab(main.Right.SelectedTab);
        Assert.False(main.IsDualPane);
        Assert.Empty(main.Right.Tabs);
        Assert.Same(main.Left, main.ActivePane);
        Assert.Same(left, main.ActiveTab);
        main.ActivePane.ReopenClosedTab();
        Assert.True(main.IsDualPane);
        Assert.Equal(_empty, Assert.Single(main.Right.Tabs).Location);
        main.Right.CloseTab(main.Right.SelectedTab);
        main.OpenInOtherPane(main.Left, _docs, newTab: true);
        Assert.Equal(_docs, Assert.Single(main.Right.Tabs).Location);
        return Task.CompletedTask;
    });

    [Fact]
    public void NewTabAcrossRevealsTheHiddenPaneAndKeepsExistingTabs() => Ui.Run(async () =>
    {
        var main = Start(dualPane: false);
        var original = main.Right.SelectedTab;
        main.OpenInOtherPane(main.Left, _docs, newTab: true);

        Assert.True(main.IsDualPane);
        Assert.Same(main.Left, main.ActivePane);
        Assert.Equal(2, main.Right.Tabs.Count);
        Assert.Contains(original!, main.Right.Tabs);
        Assert.Equal(_empty, original!.Location);
        await Ui.WaitFor(() => main.Right.SelectedTab!.Location == _docs && main.Right.SelectedTab.Results.Count == 2, "Docs in a separate tab");

        main.ActivePane = main.Right;
        main.OpenInOtherPane(main.Right, _old, newTab: true);
        Assert.Same(main.Right, main.ActivePane);
        Assert.Equal(2, main.Left.Tabs.Count);
        Assert.Equal(_old, main.Left.SelectedTab!.Location);
    });

    [Fact]
    public void FromASinglePaneItBringsUpTheSecondPaneAtThatFolder() => Ui.Run(async () =>
    {
        var main = Start(dualPane: false);
        Assert.False(main.IsDualPane);

        main.OpenInOtherPane(main.Left, _docs);

        Assert.True(main.IsDualPane);
        Assert.Same(main.Left, main.ActivePane); // you stay where you were
        await Ui.WaitFor(() => main.Right.SelectedTab!.Location == _docs && main.Right.SelectedTab.Results.Count == 2, "the right pane to show Docs");
        Assert.Equal(_root, main.Left.SelectedTab!.Location); // the pane you were in is untouched
        Assert.Single(main.Right.Tabs);
    });

    [Fact]
    public void FromTheLeftItOpensOnTheRightAndFromTheRightOnTheLeft() => Ui.Run(async () =>
    {
        var main = Start(dualPane: true);

        main.OpenInOtherPane(main.Left, _docs);
        await Ui.WaitFor(() => main.Right.SelectedTab!.Location == _docs, "the right pane to show Docs");
        Assert.Equal(_root, main.Left.SelectedTab!.Location);

        main.ActivePane = main.Right;
        main.OpenInOtherPane(main.Right, _old);
        await Ui.WaitFor(() => main.Left.SelectedTab!.Location == _old, "the left pane to show Old");
        Assert.Equal(_docs, main.Right.SelectedTab!.Location);
        Assert.Same(main.Right, main.ActivePane);
        Assert.True(main.Left.SelectedTab.CanGoBack); // it navigated the existing tab, so Back returns to what was there
    });

    [Fact]
    public void AFileIsShownSelectedInItsFolderAndATabCanBeSentAcrossAsANewTab() => Ui.Run(async () =>
    {
        var main = Start(dualPane: true);

        main.OpenInOtherPane(main.Left, _docs, select: "plan.txt");
        await Ui.WaitFor(() => main.Right.SelectedTab!.Location == _docs && main.Right.SelectedTab.Results.Count == 2, "the right pane to show Docs");
        Assert.Equal("plan.txt", main.Right.SelectedTab!.PendingSelectName);

        main.OpenInOtherPane(main.Left, _old, newTab: true);
        Assert.Equal(2, main.Right.Tabs.Count);
        Assert.Equal(_old, main.Right.SelectedTab!.Location);
    });

    [Fact]
    public void ALockedTabOnTheOtherSideKeepsItsPlaceAndGetsANewTabBesideIt() => Ui.Run(async () =>
    {
        var main = Start(dualPane: true);
        var locked = main.Right.SelectedTab!;
        locked.IsLocked = true;

        main.OpenInOtherPane(main.Left, _docs);

        Assert.Equal(_empty, locked.Location);
        Assert.Equal(2, main.Right.Tabs.Count);
        await Ui.WaitFor(() => main.Right.SelectedTab!.Location == _docs, "a new right tab showing Docs");
        Assert.False(main.Right.SelectedTab!.IsLocked);
    });

    [Fact]
    public void SavedSearchAndReopenPreserveFilterState() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var pane = main.Left;
        var tab = pane.SelectedTab!;
        tab.Recursive = true;
        tab.QueryText = "ext:txt";
        tab.DateFilter = "Today";
        tab.MatchCase = true;
        tab.ShowTiles = true;
        tab.MinSizeText = "10kb";
        var settings = new Settings();
        settings.SmartFolders.Add(tab.CaptureSmartFolder("Texts"));
        var file = Path.Combine(_root, "settings.json");
        settings.Save(file);
        var saved = Settings.Load(file).SmartFolders.Single();
        pane.OpenSaved(saved);
        Assert.Equal(saved, pane.SelectedTab!.CaptureSmartFolder("Texts") with { Tab = saved.Tab });
        pane.CloseTab(pane.SelectedTab);
        pane.ReopenClosedTab();
        Assert.Equal("ext:txt", pane.SelectedTab!.QueryText);
        Assert.True(pane.SelectedTab.Recursive);
        Assert.True(pane.SelectedTab.ShowTiles);
        Assert.True(pane.SelectedTab.MatchCase);
        Assert.Equal("Today", pane.SelectedTab.DateFilter);
        Assert.Equal("10kb", pane.SelectedTab.MinSizeText);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheLockIsShownOnTheTabAndSurvivesClosingAndReopening() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var tab = main.Left.SelectedTab!;
        string folderGlyph = tab.TabGlyph;

        tab.IsLocked = true;
        Assert.NotEqual(folderGlyph, tab.TabGlyph);
        Assert.True(tab.ToState().Locked);

        main.Left.AddTab(_docs);
        main.Left.CloseTab(tab);
        main.Left.ReopenClosedTab();
        Assert.True(main.Left.SelectedTab!.IsLocked);
        Assert.Equal(_root, main.Left.SelectedTab.Location);
        return Task.CompletedTask;
    });

    [Fact]
    public void TheThumbnailViewBelongsToItsTabAndSurvivesClosingAndReopening() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var tab = main.Left.SelectedTab!;
        tab.ShowTiles = true;
        Assert.True(tab.ToState().Tiles);

        var other = main.Left.AddTab(_docs);
        Assert.False(other.ShowTiles);
        main.Left.CloseTab(tab);
        main.Left.ReopenClosedTab();
        Assert.True(main.Left.SelectedTab!.ShowTiles);
        return Task.CompletedTask;
    });

    [Fact]
    public void ATabMovedAcrossIsTheSameTabAndTheOtherPaneBecomesActive() => Ui.Run(async () =>
    {
        var main = Start(dualPane: true);
        var stays = main.Left.SelectedTab!;
        var moved = main.Left.AddTab(_docs);
        await Ui.WaitFor(() => moved.Results.Count == 2, "Docs to load");
        moved.IsLocked = true;
        moved.QueryText = "plan";
        await Ui.WaitFor(() => moved.Results.Count == 1, "the filter to apply");

        main.MoveTab(moved, main.Right);

        Assert.Equal(new[] { stays }, main.Left.Tabs);
        Assert.Same(stays, main.Left.SelectedTab);
        Assert.True(stays.IsSelectedTab);
        Assert.Equal(2, main.Right.Tabs.Count);
        Assert.Same(moved, main.Right.Tabs[1]); // it goes on the end unless told where
        Assert.Same(moved, main.Right.SelectedTab);
        Assert.True(moved.IsSelectedTab);
        Assert.False(main.Right.Tabs[0].IsSelectedTab);
        Assert.Same(main.Right, main.ActivePane);
        // Nothing about it was rebuilt: the lock, the filter and what it had listed all came with it.
        Assert.True(moved.IsLocked);
        Assert.Equal("plan", moved.QueryText);
        Assert.Single(moved.Results);

        // It was moved, not closed, so there is nothing to reopen on the side it left.
        main.Left.ReopenClosedTab();
        Assert.Single(main.Left.Tabs);

        // And it is still alive on the other side: it goes on following its folder.
        moved.QueryText = "";
        await Ui.WaitFor(() => moved.Results.Count == 2, "the filter to clear");
    });

    [Fact]
    public void ATabCanBeDroppedAtAChosenPlaceInTheOtherStrip() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var first = main.Right.SelectedTab!;
        var second = main.Right.AddTab(_old);
        var moved = main.Left.AddTab(_docs);

        main.MoveTab(moved, main.Right, 1);

        Assert.Equal(new[] { first, moved, second }, main.Right.Tabs);
        Assert.Same(moved, main.Right.SelectedTab);
        return Task.CompletedTask;
    });

    [Fact]
    public void MovingATabToTheRightWithOnePaneShowingOpensTheSecondPane() => Ui.Run(() =>
    {
        var main = Start(dualPane: false);
        var moved = main.Left.AddTab(_docs);

        main.MoveTab(moved, main.Right);

        Assert.True(main.IsDualPane);
        Assert.Same(moved, main.Right.SelectedTab);
        Assert.Same(main.Right, main.ActivePane);
        Assert.True(main.Right.IsActive);
        Assert.Single(main.Left.Tabs);
        return Task.CompletedTask;
    });

    [Fact]
    public void TakingAPanesOnlyTabLeavesTheHomeFolderBehind() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var only = main.Left.SelectedTab!;

        main.MoveTab(only, main.Right);

        Assert.Single(main.Left.Tabs);
        Assert.NotSame(only, main.Left.SelectedTab);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), main.Left.SelectedTab!.Location);
        Assert.True(main.Left.SelectedTab.IsSelectedTab);
        Assert.Same(only, main.Right.SelectedTab);
        return Task.CompletedTask;
    });

    [Fact]
    public void ATabCanBeMovedAlongItsOwnStripWithoutChangingWhichTabIsShowing() => Ui.Run(() =>
    {
        var main = Start(dualPane: true);
        var a = main.Left.SelectedTab!;
        var b = main.Left.AddTab(_docs);
        var c = main.Left.AddTab(_old);
        Assert.Equal(new[] { a, b, c }, main.Left.Tabs);
        main.Left.SelectedTab = b;

        main.MoveTab(a, main.Left, 2);
        Assert.Equal(new[] { b, c, a }, main.Left.Tabs);
        Assert.Same(b, main.Left.SelectedTab);

        main.MoveTab(a, main.Left, 0);
        Assert.Equal(new[] { a, b, c }, main.Left.Tabs);

        main.MoveTab(a, main.Left); // no place given: the end
        Assert.Equal(new[] { b, c, a }, main.Left.Tabs);
        Assert.Same(b, main.Left.SelectedTab);
        Assert.Same(main.Left, main.ActivePane);
        return Task.CompletedTask;
    });
}
