using FastFind.Core.Indexing;
using Xunit;

namespace FastFind.Core.Tests;

public sealed class NetworkRefreshTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("FastFindShare").FullName;
    public void Dispose() => Directory.Delete(_temp, true);

    [Fact]
    public async Task LastGoodSnapshotRemainsSearchableThroughFailureAndIsReplacedAfterRetry()
    {
        using var manager = new IndexManager();
        var root = Directory.CreateDirectory(Path.Combine(_temp, "share")).FullName + "\\";
        File.WriteAllText(Path.Combine(root, "first.txt"), "data");
        var state = new VolumeState { Root = root, IsNetwork = true };
        await manager.IndexVolumeAsync(state, false);
        Assert.Equal(VolumeStatus.Ready, state.Status);
        var first = state.Index;
        Assert.NotNull(first);
        Directory.Move(Path.TrimEndingDirectorySeparator(root), Path.Combine(_temp, "offline"));
        bool availableDuringScan = false;
        manager.VolumesChanged += () =>
        {
            if (state.Scanning != 0 && state.Status == VolumeStatus.Ready && state.Error == null && state.Index == first)
                availableDuringScan = true;
        };
        await manager.IndexVolumeAsync(state, true);
        Assert.True(availableDuringScan);
        Assert.Same(first, state.Index);
        Assert.Equal(VolumeStatus.Ready, state.Status);
        Assert.NotNull(state.Error);
        Assert.True(state.NextScanUtc > DateTime.UtcNow);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "second.txt"), "data");
        await manager.IndexVolumeAsync(state, true);
        Assert.NotSame(first, state.Index);
        Assert.Null(state.Error);
        Assert.Equal(VolumeStatus.Ready, state.Status);
    }

    [Fact]
    public async Task FirstFailureIsRetriedEvenWhenThereWasNoSnapshot()
    {
        using var manager = new IndexManager();
        var state = new VolumeState { Root = Path.Combine(_temp, "missing"), IsNetwork = true };
        await manager.IndexVolumeAsync(state, false);
        Assert.Null(state.Index);
        Assert.Equal(VolumeStatus.Failed, state.Status);
        Assert.True(state.NextScanUtc > DateTime.UtcNow);
        Directory.CreateDirectory(state.Root);
        await manager.IndexVolumeAsync(state, true);
        Assert.Equal(VolumeStatus.Ready, state.Status);
    }
}
