using System.IO;
using System.Text.Json;
using FastFind.App.Services;
using FastFind.Core;
using Xunit;

namespace FastFind.App.Tests;

public sealed class RecoveryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("FastFindRecovery").FullName;
    private string Recovery => Path.Combine(_root, "records");
    private string Write(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, name);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void FailedImageAndCancelledZipLeaveExistingPartialsIntact()
    {
        var image = Write("photo.heic");
        var jpg = Write("photo.jpg.partial");
        var zip = Write("photo.zip.partial");
        Assert.ThrowsAny<Exception>(() => JpegConverter.ToJpeg(image));
        Assert.Throws<OperationCanceledException>(() => ZipOps.Compress([image], _root, new(true)));
        Assert.Equal("photo.jpg.partial", File.ReadAllText(jpg));
        Assert.Equal("photo.zip.partial", File.ReadAllText(zip));
        Assert.Empty(Directory.GetFiles(_root, ".fastfind-*"));
        Assert.False(File.Exists(Path.Combine(_root, "photo.jpg")));
        Assert.True(File.Exists(ZipOps.Compress([image], _root)));
        Assert.Equal("photo.zip.partial", File.ReadAllText(zip));
    }

    [Fact]
    public void PublishCollisionAndWriteFailureRemoveOnlyOurScratchFile()
    {
        var dest = Path.Combine(_root, "out");
        Assert.Throws<IOException>(() => StagedFile.Write(dest, file =>
        {
            file.WriteByte(1);
            Write("out");
        }));
        Assert.Throws<InvalidDataException>(() => StagedFile.Write(dest, file =>
        {
            file.WriteByte(1);
            throw new InvalidDataException();
        }, overwrite: true));
        Assert.Equal("out", File.ReadAllText(dest));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void ReplacedScratchFileIsNeitherPublishedNorDeleted()
    {
        var dest = Path.Combine(_root, "out");
        string temp = "";
        Assert.Throws<IOException>(() => StagedFile.Write(dest, stream =>
        {
            temp = stream.Name;
            stream.Close();
            File.Move(temp, temp + ".moved");
            File.WriteAllText(temp, "replacement");
        }));
        Assert.False(File.Exists(dest));
        Assert.Equal("replacement", File.ReadAllText(temp));
    }

    [Fact]
    public void SavingSettingsLeavesLegacyTempFileUntouched()
    {
        string sentinel = Write("settings.json.tmp");
        new Settings().Save(Path.Combine(_root, "settings.json"));
        Assert.Equal("settings.json.tmp", File.ReadAllText(sentinel));
    }

    [Fact]
    public void PreflightStopsWholeBatchForAnOccupiedName()
    {
        string a = Write("a"), b = Write("b"), taken = Write("taken");
        var result = BulkRename.Execute([new(a, "available", false), new(b, "taken", false)], Recovery);
        Assert.NotEmpty(result.Errors);
        Assert.Equal("a", File.ReadAllText(a));
        Assert.Equal("b", File.ReadAllText(b));
        Assert.Equal("taken", File.ReadAllText(taken));
        Assert.False(Directory.Exists(Recovery));
    }

    [Fact]
    public void LockedFileRollsBackPreviouslyStagedAndNestedChanges()
    {
        string a = Write("a"), b = Write("b");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        string child = Write(@"sub\child");
        using var locked = File.Open(b, FileMode.Open, FileAccess.Read, FileShare.Read);
        var result = BulkRename.Execute([new(a, "b", false), new(b, "a", false), new(child, "renamed", false)], Recovery);
        Assert.Contains(result.Errors, error => error.Contains("Original names restored"));
        Assert.Equal("a", File.ReadAllText(a));
        Assert.True(File.Exists(child));
        Assert.Empty(Directory.GetFiles(_root, "~ff-*"));
        Assert.Empty(Directory.GetFiles(Recovery));
    }

    [Fact]
    public void RestartCanUndoPartiallyCommittedSwapAfterUserAccepts()
    {
        string a = Write("a"), b = Write("b");
        File.SetCreationTimeUtc(a, DateTime.UtcNow.AddDays(-30));
        var entries = BulkRename.Plan([new(a, "b", false), new(b, "a", false)]);
        string path = Path.Combine(_root, "journal.json");
        File.WriteAllText(path, JsonSerializer.Serialize(entries));
        foreach (var entry in entries) File.Move(entry.Source, entry.Temp);
        File.Move(entries[0].Temp, b);
        Assert.Empty(BulkRename.Recover(path, _ => false));
        Assert.True(File.Exists(path));
        Assert.Equal("a", File.ReadAllText(b));
        Assert.Empty(BulkRename.Recover(path, _ => true));
        Assert.False(File.Exists(path));
        Assert.Equal("a", File.ReadAllText(a));
        Assert.Equal("b", File.ReadAllText(b));
    }

    [Fact]
    public void RecoveryDoesNotReplaceNewFilesAndCanBeRetried()
    {
        string a = Write("a");
        var entries = BulkRename.Plan([new(a, "b", false)]);
        string path = Path.Combine(_root, "journal.json");
        File.WriteAllText(path, JsonSerializer.Serialize(entries));
        File.Move(a, entries[0].Temp);
        File.WriteAllText(a, "new occupant");
        Assert.NotEmpty(BulkRename.Recover(path, _ => true));
        Assert.Equal("new occupant", File.ReadAllText(a));
        Assert.True(File.Exists(path));
        Assert.Equal("a", File.ReadAllText(entries[0].Temp));
        File.Move(a, Path.Combine(_root, "saved"));
        Assert.Empty(BulkRename.Recover(path, _ => true));
        Assert.Equal("a", File.ReadAllText(a));
    }

    [Fact]
    public void RecoveryLeavesAnUnrelatedReplacementAtTheTemporaryPath()
    {
        string a = Write("a");
        var plan = BulkRename.Plan([new(a, "b", false)]);
        string journal = Path.Combine(_root, "journal.json");
        File.WriteAllText(journal, JsonSerializer.Serialize(plan));
        File.Move(a, Path.Combine(_root, "elsewhere"));
        File.WriteAllText(plan[0].Temp, "unrelated");
        Assert.NotEmpty(BulkRename.Recover(journal, _ => true));
        Assert.Equal("unrelated", File.ReadAllText(plan[0].Temp));
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(journal));
    }

    [Fact]
    public void InterruptedCaseChangeRestoresExactSpelling()
    {
        string a = Write("lower.txt");
        var entries = BulkRename.Plan([new(a, "LOWER.txt", false)]);
        string path = Path.Combine(_root, "journal.json");
        File.WriteAllText(path, JsonSerializer.Serialize(entries));
        File.Move(a, entries[0].Temp);
        File.Move(entries[0].Temp, entries[0].Target);
        Assert.Empty(BulkRename.Recover(path, _ => true));
        Assert.Contains(a, Directory.GetFiles(_root));
    }
}
