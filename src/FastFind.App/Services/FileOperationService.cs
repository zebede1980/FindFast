using System.IO;
using FastFind.Core.Browse;
using static FastFind.App.Services.FileOperations;

namespace FastFind.App.Services;

public sealed record FileOperation(Kind Kind, IReadOnlyList<string> Paths, string? Destination = null);
public sealed record OperationProgress(Guid Id, Kind Kind, int Requested, Outcome? Result);
public sealed record RenameRecord(Guid Id, string From, string To);
public sealed record RenameItem(string Path, string NewName, bool IsDirectory);
public sealed record RenameResult(int Completed, List<string> Errors);

/// <summary>UI-thread entry point. The caller confirms destructive actions. Once Windows starts,
/// cancellation and individual file conflicts are handled in its native progress dialog.</summary>
public interface IFileOperationService
{
    Task<Outcome> ExecuteAsync(FileOperation operation, IProgress<OperationProgress>? progress = null, CancellationToken ct = default);
    string? Create(string parent, string name, bool directory);
    string? Rename(string path, string newName);
    RenameResult RenameMany(IEnumerable<RenameItem> items);
    RenameRecord? LastRename { get; }
    Task<string?> UndoAsync(Guid id, CancellationToken ct = default);
}

public sealed class FileOperationService : IFileOperationService
{
    private readonly string _recoveryDirectory;
    public FileOperationService() : this(BulkRename.RecoveryDirectory) { }
    internal FileOperationService(string recoveryDirectory) => _recoveryDirectory = recoveryDirectory;

    private sealed record Stamp(string Identity, DateTime Created, DateTime Written, FileAttributes Attributes);
    private readonly List<(RenameRecord Record, Stamp Stamp)> _renames = new();
    public RenameRecord? LastRename => _renames.LastOrDefault().Record;

    public async Task<Outcome> ExecuteAsync(FileOperation operation, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (kind, paths, folder) = operation;
        if (!Enum.IsDefined(kind) || paths.Count == 0 || paths.Any(string.IsNullOrWhiteSpace) ||
            (kind is Kind.Move or Kind.Copy) != !string.IsNullOrWhiteSpace(folder))
            return new(kind, paths.Count, true, "Invalid file operation.");
        var started = new OperationProgress(Guid.NewGuid(), kind, paths.Count, null);
        progress?.Report(started);
        Outcome result;
        try { result = await RunAsync(kind, paths, folder, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { result = new(kind, paths.Count, true, ex.Message); }
        progress?.Report(started with { Result = result });
        return result;
    }

    public string? Create(string parent, string name, bool directory)
    {
        string? error;
        if (directory) CreateFolder(parent, name, out error);
        else CreateFile(parent, name, out error);
        return error;
    }

    private static Stamp? Inspect(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            string identity = PathUtil.FolderIdentity(path);
            if (identity.Length == 0 || attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return new(identity, File.GetCreationTimeUtc(path), File.GetLastWriteTimeUtc(path), attributes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public string? Rename(string path, string newName)
    {
        if (ValidateName(newName) is { } problem) return problem;
        var before = Inspect(path);
        var error = ShellFileOps.Rename(path, newName);
        if (error != null || before == null) return error;
        var target = Path.Combine(Path.GetDirectoryName(path)!, newName);
        if (path != target && Inspect(target) is { } after && before.Identity == after.Identity)
        {
            if (_renames.Count == 50) _renames.RemoveAt(0);
            _renames.Add((new(Guid.NewGuid(), path, target), after));
        }
        return null;
    }

    // Undo only verified single renames. Shell operations can be partial or have user-chosen targets.
    public async Task<string?> UndoAsync(Guid id, CancellationToken ct = default)
    {
        if (LastRename?.Id != id) return "This rename is no longer the latest one.";
        var (record, stamp) = _renames[^1];
        var error = await Task.Run(() =>
        {
            if (Inspect(record.To) != stamp) return "The item changed or was replaced. Its name was left alone.";
            ct.ThrowIfCancellationRequested();
            return ShellFileOps.Rename(record.To, Path.GetFileName(record.From));
        }, ct);
        if (error == null) _renames.RemoveAll(r => r.Record.Id == id);
        return error;
    }

    public RenameResult RenameMany(IEnumerable<RenameItem> items)
        => BulkRename.Execute(items, _recoveryDirectory);
}
