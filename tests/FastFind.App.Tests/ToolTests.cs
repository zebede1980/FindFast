using System.Data;
using System.IO;
using System.IO.Compression;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FastFind.App.Services;
using FastFind.App.ViewModels;
using FastFind.App.Views;
using FastFind.Core.Api;
using FastFind.Core.Indexing;
using FastFind.Core.Usage;
using Xunit;

namespace FastFind.App.Tests;

public sealed class ToolTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("FastFindTools").FullName;
    private string Root => Directory.CreateDirectory(Path.Combine(_temp, "data")).FullName;
    private string Write(string name, string data)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllText(path, data);
        return path;
    }
    public void Dispose() => Directory.Delete(_temp, true);

    [Fact]
    public async Task ManifestSupportsMovedRootAndAllChangeTypes()
    {
        string manifest = Path.Combine(_temp, "check.ffhash");
        Write("same", "abc");
        Write("different", "ABC");
        Write("gone", "x");
        var original = await Integrity.Scan(Root, manifest, true, default);
        Assert.Contains(original, r => r.Sha256 == "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
        var moved = Path.Combine(_temp, "moved");
        Directory.Move(Root, moved);
        File.WriteAllText(Path.Combine(moved, "different"), "DEF");
        File.WriteAllText(Path.Combine(moved, "new"), "new");
        File.Delete(Path.Combine(moved, "gone"));
        var changes = await Integrity.Scan(moved, manifest, false, default);
        Assert.Equal(new[] { "Added", "Missing", "Modified", "Verified" }, changes.Select(c => c.Status).Order());
    }

    [Fact]
    public async Task ManifestRejectsTraversalAndCancelledSaveLeavesOriginal()
    {
        string path = Write("bad.ffhash", "{\"Version\":1,\"Files\":{\"../outside\":\"" + new string('A', 64) + "\"}}");
        await Assert.ThrowsAsync<InvalidDataException>(() => Integrity.Scan(Root, path, false, default));
        var before = File.ReadAllText(path);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Integrity.Scan(Root, path, true, new(true)));
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void HistorySeparatesLikelyMovesAndSupportsRetention()
    {
        var today = DateTime.Today;
        string moved = Write("old", "move");
        Write("edit", "x");
        var gone = Write("gone", "abcd1234");
        var history = new DiskHistory(_temp, SizeTreeLoader.FromDisk(Root));
        var snapshot = Assert.Single(history.RecordFiles(today, default, 7));
        File.Move(moved, Path.Combine(Root, "new"));
        File.Delete(gone);
        Write("added", "z");
        Write("edit", "grew");
        var later = new DiskHistory(_temp, SizeTreeLoader.FromDisk(Root));
        Assert.Equal(snapshot, Assert.Single(later.RecordFiles(today, default, 7)));
        var changes = later.Changes(snapshot, default);
        Assert.Contains(changes, c => c.State == "Possible move" && c.Previous == moved);
        Assert.Contains(changes, c => c.State == "Modified" && c.Delta == 3);
        Assert.Contains(changes, c => c.State == "Removed" && c.Path == gone);
        Assert.Contains(changes, c => c.State == "Created");
        var second = later.RecordFiles(today.AddDays(1), default, 7)[0];
        Assert.Equal(changes, history.Changes(snapshot, default, second));
        for (int i = 1; i <= 8; i++) later.RecordFiles(today.AddDays(i), default, 7);
        Assert.False(File.Exists(snapshot));
    }

    [Fact]
    public void DailyCaptureOnlyRunsOnceAndRejectsReplacedLocation()
    {
        var data = Write("example", "abc");
        var index = new StubIndex();
        var today = DateTime.Today;
        var tracked = new HistoryLocation(Root, FastFind.Core.Browse.PathUtil.FolderIdentity(Root), 30);
        Assert.True(HistoryTracking.Capture(index, _temp, tracked, today, default));
        Assert.True(DiskHistory.Recorded(_temp, tracked, today));
        File.AppendAllText(data, "def");
        Assert.False(HistoryTracking.Capture(index, _temp, tracked, today, default));
        var history = new DiskHistory(_temp, SizeTreeLoader.FromDisk(Root));
        var folders = history.Record(today.AddDays(1), default);
        Assert.Equal(3, Assert.Single(history.Compare(folders[1], default, folders[0])).Delta);
        Assert.Throws<IOException>(() => HistoryTracking.Capture(index, _temp,
            tracked with { Identity = "another volume" }, today.AddDays(1), default));
    }

    private static VolumeInfo Volume(string root, bool network = false, VolumeStatus status = VolumeStatus.Ready, string progress = "")
        => new() { Root = root, IsNetwork = network, Status = status, ProgressText = progress };

    [Fact]
    public void IndexedLocalDrivesAreRecordedWithoutBeingAsked()
    {
        var settings = new Settings { HistoryLocations = [new(@"D:\", "id", 30), new(@"C:\work", "id", 180)] };
        VolumeInfo[] volumes = [Volume(@"C:\"), Volume(@"d:\"), Volume(@"E:\", status: VolumeStatus.Indexing), Volume(@"\\nas\share", network: true)];

        var plan = HistoryTracking.Planned(settings, volumes);
        Assert.Equal(new[] { @"D:\", @"C:\work", @"C:\" }, plan.Select(p => p.Root));
        Assert.Equal((90, 7), (plan[2].Days, plan[2].FileDays));
        Assert.Equal((30, 7), (plan[0].Days, plan[0].FileDays));
        Assert.Equal((180, 180), (plan[1].Days, plan[1].FileDays));

        settings.DailyHistory = false;
        Assert.Equal(settings.HistoryLocations, HistoryTracking.Planned(settings, volumes));
    }

    [Fact]
    public void ADriveCanBeLeftOutAndPutBack()
    {
        var settings = new Settings();
        VolumeInfo[] volumes = [Volume(@"C:\"), Volume(@"E:\")];

        Assert.Null(HistoryTracking.SetDaily(settings, volumes, @"e:\", "id", null));
        Assert.Equal(@"C:\", Assert.Single(HistoryTracking.Planned(settings, volumes)).Root);

        // Asking for the usual retention returns it to the automatic ones rather than pinning it.
        Assert.Equal(90, HistoryTracking.SetDaily(settings, volumes, @"E:\", "id", 90)!.Days);
        Assert.Empty(settings.HistorySkipped);
        Assert.Empty(settings.HistoryLocations);

        HistoryTracking.SetDaily(settings, volumes, @"E:\", "id", 365);
        Assert.Equal(365, HistoryTracking.Planned(settings, volumes).Single(p => p.Root == @"E:\").Days);

        // Stopping a drive that has its own retention must not let it slip back in as an automatic one.
        HistoryTracking.SetDaily(settings, volumes, @"E:\", "id", null);
        Assert.Equal(@"C:\", Assert.Single(HistoryTracking.Planned(settings, volumes)).Root);

        // A folder that is not a drive is simply forgotten.
        HistoryTracking.SetDaily(settings, volumes, @"C:\work", "id", 30);
        HistoryTracking.SetDaily(settings, volumes, @"C:\work", "id", null);
        Assert.Empty(settings.HistoryLocations);
        Assert.Equal(@"E:\", Assert.Single(settings.HistorySkipped));
    }

    [Fact]
    public void ScheduledCaptureNeverSavesAHalfReadDrive()
    {
        string drive = Path.GetPathRoot(_temp)!;
        var location = new HistoryLocation(drive, "", 90);
        string storage = Path.Combine(_temp, "saved");
        foreach (var volume in new[]
        {
            Volume(drive, progress: "Cached; refreshing"),   // yesterday's cache, still being brought up to date
            Volume(drive, status: VolumeStatus.Indexing),
            Volume(drive),                                   // ready, but the index does not answer: must not walk the disk instead
        })
        {
            var index = new StubIndex { Volumes = [volume] };
            Assert.Throws<IOException>(() => HistoryTracking.Capture(index, storage, location, DateTime.Today, default));
        }
        Assert.False(Directory.Exists(storage));
    }

    [Fact]
    public void ALoneSnapshotIsNotReportedAsNothingChanged()
    {
        var saved = new DateTime(2026, 12, 21, 17, 42, 0);
        Assert.Contains("nothing earlier to compare with", AnalysisWindow.OnlySnapshot(true, saved, fromMap: true));
        Assert.Contains("17:42", AnalysisWindow.OnlySnapshot(false, saved, fromMap: false));
        Assert.Contains("Refresh the disk map", AnalysisWindow.OnlySnapshot(false, saved, fromMap: true));
    }

    [Fact]
    public void CollectionArchiveKeepsBothSameNamedFiles()
    {
        var one = Write("same.txt", "one");
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "other")).FullName, "same.txt");
        File.WriteAllText(other, "two");
        using var archive = ZipFile.OpenRead(ZipOps.Compress([one, other], _temp));
        Assert.NotNull(archive.GetEntry("same.txt"));
        Assert.NotNull(archive.GetEntry("same (2).txt"));
    }

    [Fact]
    public void HeatmapGroupsAndRanksCaseInsensitiveFolderNames()
    {
        var rows = FolderHeat.Summarize([
            new(DateTime.Now, "Created", @"C:\logs\x", null),
            new(DateTime.Now, "Renamed", @"C:\LOGS\y", "x"),
            new(DateTime.Now, "Deleted", @"C:\other\z", null)]);
        Assert.Equal(1, rows[0].Created);
        Assert.Equal(1, rows[0].Renamed);
        Assert.Equal(2, rows[0].Total);
        Assert.Equal(.5, rows[1].Heat);
    }

    [Fact]
    public void SettingsPersistCollectionsAndTracking()
    {
        var collection = new FileCollection { Name = "Stuff" };
        string file = Write("item", "abc");
        collection.Add([file, file.ToUpperInvariant()]);
        var settings = new Settings { Collections = [collection], ThumbnailPixels = 160, HistoryLocations = [new(Root, "id", 90)] };
        var path = Path.Combine(_temp, "settings.json");
        settings.Save(path);
        var saved = Settings.Load(path);
        Assert.Equal(file, Assert.Single(Assert.Single(saved.Collections).Paths));
        Assert.Equal(160, saved.ThumbnailPixels);
        Assert.Equal(90, Assert.Single(saved.HistoryLocations).Days);
        Assert.True(saved.DailyHistory);
    }

    private static object? Preview(string path)
    {
        var file = new FileInfo(path);
        return QuickLookWindow.Read(new FileRow(0, new FileEntry(file.Name, file.DirectoryName!, file.Length, 0, 0, file.Attributes)), default);
    }

    [Fact]
    public void PreviewFormatsStructuredDataAndListsZipWithoutExtracting()
    {
        Assert.Contains("\n", Assert.IsType<string>(Preview(Write("data.json", "{\"a\":1}"))));
        var csv = Assert.IsType<DataTable>(Preview(Write("test.csv", "a,\"x,y\"\n1,2")));
        Assert.Equal("x,y", csv.Rows[0][1]);
        string zip = Path.Combine(Root, "test.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry("sub/file.txt");
        var table = Assert.IsType<DataTable>(Preview(zip));
        Assert.Equal("sub/file.txt", table.Rows[0][0]);
        Assert.False(Directory.Exists(Path.Combine(Root, "sub")));
    }

    [Fact]
    public void ImagePreviewIsDetachedAndThumbnailSizeSurvivesReopening() => Ui.Run(() =>
    {
        var image = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[64], 16);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        var path = Path.Combine(Root, "sample.png");
        using (var output = File.Create(path)) png.Save(output);
        var loaded = Assert.IsAssignableFrom<BitmapSource>(Preview(path));
        Assert.True(loaded.IsFrozen);
        File.Delete(path);
        Assert.Equal(4, loaded.PixelWidth);
        using var tab = new FileTabViewModel(new StubIndex(), Root) { ThumbnailPixels = 224 };
        using var restored = new FileTabViewModel(new StubIndex(), Root);
        restored.ApplySmartFolder(tab.CaptureSmartFolder("Images"));
        var sample = Write("note.txt", "sample");
        var view = new QuickLookWindow(tab, new FileRow(0, new FileEntry(Path.GetFileName(sample), Root, 6, 0, 0, 0)));
        var content = (System.Windows.Controls.DockPanel)view.Content;
        content.Measure(new System.Windows.Size(960, 700));
        content.Arrange(new System.Windows.Rect(0, 0, 960, 700));
        Assert.NotNull(view.FindName("CanvasHost"));
        view.Close();
        Assert.Equal(244, restored.TileWidth);
        Assert.Equal(284, restored.TileHeight);
        return Task.CompletedTask;
    });
}
