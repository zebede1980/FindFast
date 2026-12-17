using System.IO;
using FastFind.Core.Api;
using FastFind.Core.Browse;
using FastFind.Core.Duplicates;
using FastFind.Core.Indexing;
using FastFind.Core.Search;

namespace FastFind.App.Services;

public sealed record TextHit(string Path, int Line, string Excerpt);

public static class TextSearch
{
    private static readonly HashSet<string> Extensions = new(
        "txt csv tsv log json jsonl xml md markdown yaml yml ini config toml cs csproj sln xaml html htm css js jsx ts tsx py java c cpp h hpp rs go sql ps1 bat cmd sh vb php rb swift kt vue fs razor".Split(' '),
        StringComparer.OrdinalIgnoreCase);

    // Own a result handle for the duration of the scan, independent of live tab refreshes.
    public static async Task<IResultSet> Candidates(IIndexService index, SearchRequest request, string root, bool recursive, CancellationToken ct)
    {
        if (root.Length == 0) return await index.SearchAsync(request, ct);
        if (recursive && index.Volumes.Any(v => v.Covers(root)))
        {
            request.ScopeFolder = root;
            return await index.SearchAsync(request, ct);
        }
        VolumeIndex source;
        if (recursive) source = DirectoryWalkIndexer.Build(root, null, ct);
        else
        {
            var listing = FolderListing.Load(root, ct);
            if (listing.Error != null) throw new IOException(listing.Error);
            source = listing.Index;
        }
        return new LocalResultSet(SearchEngine.Search(new[] { source }, request.ToQuery(), request.Sort, request.Descending, ct));
    }

    public static bool Eligible(FileEntry file) => !file.IsDeleted && !file.IsDirectory &&
        Extensions.Contains(Path.GetExtension(file.Name!).TrimStart('.')) && Local(file.Attributes);

    private static bool Local(FileAttributes attributes) =>
        !attributes.HasFlag(FileAttributes.ReparsePoint) && !DuplicateFinder.IsOnlineOnly(attributes);

    // Keep the tail of each block for matches crossing a read boundary, even on huge single-line logs.
    public static TextHit? First(string path, string term, bool matchCase, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(term);
        ct.ThrowIfCancellationRequested();
        if (!Local(File.GetAttributes(path))) return null;
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var buffer = new char[16384 + term.Length];
        int kept = 0, line = 1;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = reader.Read(buffer, kept, buffer.Length - kept);
            if (read == 0) return null;
            var block = buffer.AsSpan(0, kept + read);
            if (block.Contains('\0')) return null;
            int at = block.IndexOf(term, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                int start = Math.Max(at - 80, block[..at].LastIndexOf('\n') + 1);
                int end = block[at..].IndexOf('\n');
                end = Math.Min(at + term.Length + 100, end < 0 ? block.Length : at + end);
                return new(path, line + block[..at].Count('\n'), block[start..end].ToString().TrimEnd('\r'));
            }
            kept = Math.Min(term.Length - 1, block.Length);
            line += block[..(block.Length - kept)].Count('\n');
            block[^kept..].CopyTo(buffer);
        }
    }
}
