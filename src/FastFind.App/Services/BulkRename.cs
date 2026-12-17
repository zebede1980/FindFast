using System.IO;
using System.Text.Json;
using FastFind.Core.Browse;

namespace FastFind.App.Services;

/// <summary>Stage each sibling set, then commit it. Reverse both passes in reverse depth order,
/// so a restored parent makes its original child paths usable again.</summary>
internal static class BulkRename
{
    internal static string RecoveryDirectory => Path.Combine(Logger.Directory, "RenameRecovery");
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private const byte Finished = (byte)'!';
    internal sealed record Entry(string Source, string Temp, string Target, string Identity, bool Folder);

    private static bool Matches(Entry item, string path)
    {
        if (string.IsNullOrEmpty(item.Identity) || PathUtil.FolderIdentity(path) != item.Identity) return false;
        var attributes = File.GetAttributes(path);
        // NTFS can reuse the previous occupant's creation time when two names are swapped.
        return !attributes.HasFlag(FileAttributes.ReparsePoint) && attributes.HasFlag(FileAttributes.Directory) == item.Folder;
    }

    private static bool Occupied(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static Entry[] Plan(IEnumerable<RenameItem> items)
    {
        var sources = new HashSet<string>(Names);
        var targets = new HashSet<string>(Names);
        var identities = new HashSet<string>();
        var plan = new List<Entry>();
        foreach (var item in items)
        {
            var source = Path.GetFullPath(item.Path);
            string parent = Path.GetDirectoryName(source) ?? throw new IOException($"Cannot rename a root: {source}");
            if (FileOperations.ValidateName(item.NewName) is { } error) throw new IOException($"{source}: {error}");
            string target = Path.Combine(parent, item.NewName);
            if (target == source) continue;
            if (!sources.Add(source) || !targets.Add(target)) throw new IOException($"Duplicate source or destination: {target}");
            var entry = new Entry(source, Path.Combine(parent, $"~ff-rename-{Guid.NewGuid():N}"), target,
                PathUtil.FolderIdentity(source), item.IsDirectory);
            if (!Matches(entry, source)) throw new IOException($"Missing, linked or unverifiable item: {source}");
            if (!identities.Add(entry.Identity)) throw new IOException($"Two selected names refer to the same item: {source}");
            plan.Add(entry);
        }
        foreach (var item in plan)
            if (!sources.Contains(item.Target) && Occupied(item.Target)) throw new IOException($"Already exists: {item.Target}");
        return plan.ToArray();
    }

    private static void Move(Entry item, string from, string to)
    {
        if (!Matches(item, from)) throw new IOException($"Missing or replaced item: {from}");
        if (Occupied(to)) throw new IOException($"Already exists: {to}");
        if (item.Folder) Directory.Move(from, to);
        else File.Move(from, to);
    }

    private static IEnumerable<IGrouping<int, Entry>> Levels(Entry[] plan)
        => plan.GroupBy(i => i.Source.Count(c => c == Path.DirectorySeparatorChar));

    private static bool OriginalName(Entry item)
    {
        if (!Matches(item, item.Source)) return false;
        if (!Names.Equals(item.Source, item.Target)) return true;
        // On a case-insensitive volume both spellings resolve to the same file.
        return Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(item.Source)!, Path.GetFileName(item.Source))
            .Any(p => Path.GetFileName(p) == Path.GetFileName(item.Source));
    }

    private static void Restore(Entry[] plan, List<string> errors)
    {
        // A pass can have stopped anywhere. Only move a name that still holds the recorded item.
        void Reverse(Entry entry, string from, string to)
        {
            try { if (Matches(entry, from)) Move(entry, from, to); }
            catch (Exception ex) { errors.Add($"Could not restore {entry.Source} from {from}: {ex.Message}"); }
        }
        foreach (var level in Levels(plan).OrderBy(g => g.Key))
        {
            foreach (var item in level)
                if (!OriginalName(item)) Reverse(item, item.Target, item.Temp);
            foreach (var item in level) Reverse(item, item.Temp, item.Source);
            foreach (var item in level)
                if (!OriginalName(item))
                    errors.Add($"Restore {item.Source} manually. Check {item.Temp} and {item.Target}.");
            if (errors.Count != 0) break;
        }
    }

    private static void Finish(FileStream journal)
    {
        // A crash between committing and deleting the record must not undo a successful batch.
        journal.Position = journal.Length;
        journal.WriteByte(Finished);
        journal.Flush(true);
    }

    private static void RemoveFinished(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) { Logger.Warn($"Could not remove completed rename record {path}: {ex.Message}"); }
    }

    internal static RenameResult Execute(IEnumerable<RenameItem> items, string directory)
    {
        var errors = new List<string>();
        string path = Path.Combine(directory, $"{Guid.NewGuid():N}.json");
        try
        {
            var plan = Plan(items);
            if (plan.Length == 0) return new(0, errors);
            Directory.CreateDirectory(directory);
            using (var journal = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                // No rename is allowed until the complete plan is durable.
                JsonSerializer.Serialize(journal, plan);
                journal.Flush(true);
                try
                {
                    foreach (var level in Levels(plan).OrderByDescending(g => g.Key))
                    {
                        foreach (var item in level) Move(item, item.Source, item.Temp);
                        foreach (var item in level) Move(item, item.Temp, item.Target);
                    }
                }
                catch (Exception ex)
                {
                    Restore(plan, errors);
                    if (errors.Count != 0)
                    {
                        errors.Insert(0, $"Recovery incomplete. Record: {path}\n{ex.Message}");
                        return new(0, errors);
                    }
                    errors.Add($"Original names restored. {ex.Message}");
                }
                Finish(journal);
            }
            RemoveFinished(path);
            return new(errors.Count == 0 ? plan.Length : 0, errors);
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
            if (File.Exists(path)) errors.Insert(0, $"Check recovery record: {path}");
            return new(0, errors);
        }
    }

    internal static List<string> Recover(string path, Func<Entry[], bool> confirm)
    {
        var errors = new List<string>();
        try
        {
            using (var journal = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                journal.Position = Math.Max(0, journal.Length - 1);
                if (journal.ReadByte() != Finished)
                {
                    journal.Position = 0;
                    var plan = JsonSerializer.Deserialize<Entry[]>(journal) ?? throw new InvalidDataException();
                    foreach (var item in plan)
                    {
                        var parent = Path.GetDirectoryName(item.Source);
                        if (!Path.IsPathFullyQualified(item.Source) || !Names.Equals(parent, Path.GetDirectoryName(item.Temp))
                            || !Names.Equals(parent, Path.GetDirectoryName(item.Target))
                            || !Path.GetFileName(item.Temp).StartsWith("~ff-rename-", StringComparison.Ordinal))
                            throw new InvalidDataException("Unexpected rename paths.");
                    }
                    if (!confirm(plan)) return errors;
                    Restore(plan, errors);
                    if (errors.Count != 0) return errors;
                    Finish(journal);
                }
            }
            RemoveFinished(path);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { /* Another instance owns the record. */ }
        catch (Exception ex) { errors.Add(ex.Message); }
        return errors;
    }
}
