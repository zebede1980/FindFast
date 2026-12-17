using System.IO;
using System.Security.Cryptography;
using FastFind.Core.Duplicates;

namespace FastFind.App.Services;

public sealed record ComparisonRow(string Relative, string Status, long? LeftBytes, long? RightBytes, string Path);

public static class FolderComparison
{
    private sealed record Item(string Path, bool Folder, long? Size, DateTime Modified, bool Skip);

    private static Dictionary<string, Item> Read(string root, bool recursive, CancellationToken ct)
    {
        var items = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(root));
        while (pending.TryPop(out var folder))
        {
            // Abort on inaccessible subtrees instead of reporting their contents as missing.
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                bool skip = entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || DuplicateFinder.IsOnlineOnly(entry.Attributes);
                items.Add(Path.GetRelativePath(root, entry.FullName), new(entry.FullName, entry is DirectoryInfo,
                    (entry as FileInfo)?.Length, entry.LastWriteTimeUtc, skip));
                if (recursive && !skip && entry is DirectoryInfo child) pending.Push(child);
            }
        }
        return items;
    }

    public static IEnumerable<ComparisonRow> Compare(string left, string right, bool recursive, bool verify, CancellationToken ct)
    {
        var a = Read(left, recursive, ct);
        var b = Read(right, recursive, ct);
        foreach (var key in a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var x = a.GetValueOrDefault(key);
            var y = b.GetValueOrDefault(key);
            string status = (x, y) switch
            {
                ({ Skip: true }, _) or (_, { Skip: true }) => "Skipped link / cloud",
                (null, _) => "Right only",
                (_, null) => "Left only",
                _ when x.Folder != y.Folder => "File vs folder",
                _ when x.Folder => "Both folders",
                _ when x.Size != y.Size => "Different size",
                _ when verify => Verify(x, y, ct),
                _ when x.Modified == y.Modified => "Same metadata",
                _ => x.Modified > y.Modified ? "Left newer" : "Right newer"
            };
            yield return new(key, status, x?.Size, y?.Size, (x ?? y!).Path);
        }
    }

    private static string Verify(Item a, Item b, CancellationToken ct)
    {
        byte[] Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return SHA256.HashDataAsync(stream, ct).AsTask().GetAwaiter().GetResult();
        }
        try { return Hash(a.Path).SequenceEqual(Hash(b.Path)) ? "Identical" : "Different content"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Unreadable"; }
    }
}
