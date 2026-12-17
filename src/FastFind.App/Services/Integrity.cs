using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using FastFind.Core;
using FastFind.Core.Duplicates;

namespace FastFind.App.Services;

public sealed record Digest(string Path, string Status, string? Sha256);
public sealed record HashManifest(int Version, Dictionary<string, string> Files);

public static class Integrity
{
    private static bool Skip(FileAttributes attributes)
        => attributes.HasFlag(FileAttributes.ReparsePoint) || DuplicateFinder.IsOnlineOnly(attributes);

    public static async Task<Digest> Hash(string file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (Skip(File.GetAttributes(file))) return new(file, "Link / online only", null);
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return new(file, "Hashed", Convert.ToHexString(await SHA256.HashDataAsync(input, ct)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(file, $"Unreadable · {ex.Message}", null);
        }
    }

    public static async Task<List<Digest>> Scan(string root, string manifestPath, bool create,
        CancellationToken ct, IProgress<int>? progress = null)
    {
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!create)
        {
            using var input = File.OpenRead(manifestPath);
            var manifest = await JsonSerializer.DeserializeAsync<HashManifest>(input, cancellationToken: ct);
            if (manifest is not { Version: 1, Files: not null }) throw new InvalidDataException("Invalid FastFind manifest.");
            foreach (var (key, hash) in manifest.Files)
            {
                if (Path.IsPathRooted(key) || key.Split('\\', '/').Any(s => s is "" or "." or ".." || s.Contains(':'))
                    || hash == null || hash.Length != 64 || !hash.All(Uri.IsHexDigit) || !expected.TryAdd(key, hash))
                    throw new InvalidDataException("Invalid manifest entry.");
            }
        }
        var results = new List<Digest>();
        var folders = new Stack<string>();
        folders.Push(root);
        // Walk the chosen folder independently. Never open paths supplied by a manifest.
        while (folders.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (entry.FullName.Equals(manifestPath, StringComparison.OrdinalIgnoreCase)) continue;
                string key = Path.GetRelativePath(root, entry.FullName);
                if (Skip(entry.Attributes))
                {
                    results.Add(new(entry.FullName, "Link / online only", null));
                    expected.Remove(key);
                    if (entry is DirectoryInfo)
                        foreach (string child in expected.Keys.Where(k => k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToArray())
                            expected.Remove(child);
                    continue;
                }
                if (entry is DirectoryInfo) { folders.Push(entry.FullName); continue; }
                var digest = await Hash(entry.FullName, ct);
                if (create)
                {
                    if (digest.Sha256 == null) throw new IOException($"Cannot create manifest. {digest.Status} · {entry.FullName}");
                    expected.Add(key, digest.Sha256);
                }
                else
                {
                    bool known = expected.Remove(key, out string? old);
                    if (digest.Sha256 != null)
                        digest = digest with { Status = !known ? "Added" :
                            digest.Sha256.Equals(old, StringComparison.OrdinalIgnoreCase) ? "Verified" : "Modified" };
                }
                results.Add(digest);
                if (results.Count % 50 == 0) progress?.Report(results.Count);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (create)
            StagedFile.Write(manifestPath, file => JsonSerializer.Serialize(file, new HashManifest(1, expected)), overwrite: true);
        else
            foreach (string key in expected.Keys) results.Add(new(Path.Combine(root, key), "Missing", null));
        return results;
    }
}

public sealed class FileCollection
{
    public string Name { get; set; } = "";
    public List<string> Paths { get; set; } = new();
    public void Add(IEnumerable<string> paths) => Paths = Paths.Union(paths, StringComparer.OrdinalIgnoreCase).ToList();
}
