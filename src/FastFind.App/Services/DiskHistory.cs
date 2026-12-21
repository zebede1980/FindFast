using FastFind.Core;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FastFind.Core.Usage;

namespace FastFind.App.Services;

public readonly record struct FolderTotal(long Bytes, int Files);
public sealed record FolderChange(string Path, long Before, long Now, int FileChange, string State)
{
    public long Delta => Now - Before;
}

public sealed partial class DiskHistory(string directory, SizeTree tree)
{
    private SizeTree Source => tree;
    private readonly string _folder = Folder(directory, tree.RootPath, tree.RootIdentity);
    private static string Folder(string directory, string root, string identity) =>
        Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant() + "|" + identity))));

    internal static bool Recorded(string directory, HistoryLocation location, DateTime day)
    {
        string folder = Folder(directory, location.Root, location.Identity);
        return File.Exists(Path.Combine(folder, Name(day))) && File.Exists(Path.Combine(folder, "Files", Name(day)));
    }

    private static string Name(DateTime day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".gz";
    public bool HasFolders(DateTime day) => File.Exists(Path.Combine(_folder, Name(day)));
    public bool HasFiles(DateTime day) => File.Exists(Path.Combine(FileDirectory, Name(day)));

    private static Dictionary<string, FolderTotal> ReadTree(SizeTree source, CancellationToken ct)
    {
        var totals = new Dictionary<string, FolderTotal>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < source.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (source.IsDirectory(i) && !source.IsRemoved(i))
                totals.Add(source.GetPath(i), new(source.Size(i), source.FileCount(i)));
        }
        return totals;
    }

    // First measurement of each day is the baseline. Never replace it on a refresh.
    public string[] Record(DateTime date, CancellationToken ct, int keep = 30)
    {
        Directory.CreateDirectory(_folder);
        string final = Path.Combine(_folder, date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".gz");
        if (!File.Exists(final))
        {
            try
            {
                StagedFile.Write(final, file =>
                {
                    using var writer = new BinaryWriter(new GZipStream(file, CompressionLevel.Fastest, true));
                    foreach (var (path, total) in ReadTree(tree, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        writer.Write(path);
                        writer.Write(total.Bytes);
                        writer.Write(total.Files);
                    }
                    writer.Write("");
                });
            }
            catch (IOException) when (File.Exists(final)) { }
        }
        var files = Directory.GetFiles(_folder, "????-??-??.gz").OrderDescending(StringComparer.Ordinal).ToArray();
        keep = Math.Clamp(keep, 1, 365);
        foreach (var old in files.Skip(keep)) File.Delete(old);
        return files.Take(keep).ToArray();
    }

    private static Dictionary<string, FolderTotal> ReadSavedTotals(string path, CancellationToken ct)
    {
        var totals = new Dictionary<string, FolderTotal>(StringComparer.OrdinalIgnoreCase);
        using var reader = new BinaryReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        while (reader.ReadString() is { Length: > 0 } folder)
        {
            ct.ThrowIfCancellationRequested();
            totals.Add(folder, new(reader.ReadInt64(), reader.ReadInt32()));
        }
        return totals;
    }

    public List<FolderChange> Compare(string snapshot, CancellationToken ct, string? end = null)
    {
        using var reader = new BinaryReader(new GZipStream(File.OpenRead(snapshot), CompressionMode.Decompress));
        var current = end == null ? ReadTree(tree, ct) : ReadSavedTotals(end, ct);
        var changes = new List<FolderChange>();
        while (reader.ReadString() is { Length: > 0 } path)
        {
            ct.ThrowIfCancellationRequested();
            var previous = new FolderTotal(reader.ReadInt64(), reader.ReadInt32());
            bool exists = current.Remove(path, out var now);
            if (!exists || now != previous)
                changes.Add(new(path, previous.Bytes, now.Bytes, now.Files - previous.Files, !exists ? "Removed" :
                    now.Bytes > previous.Bytes ? "Grew" : now.Bytes < previous.Bytes ? "Shrank" : "Count changed"));
        }
        foreach (var (path, now) in current) changes.Add(new(path, 0, now.Bytes, now.Files, "New"));
        return changes.OrderByDescending(c => Math.Abs(c.Delta)).ToList();
    }
}
