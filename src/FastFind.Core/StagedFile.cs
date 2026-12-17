using FastFind.Core.Browse;

namespace FastFind.Core;

/// <summary>Write a private sibling, close it, then publish it in a single same-directory move.</summary>
public static class StagedFile
{
    public static void Write(string destination, Action<FileStream> write, bool overwrite = false,
        string? backup = null, int bufferSize = 4096)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        string temp = Path.Combine(folder, $".fastfind-{Guid.NewGuid():N}.partial");
        // CreateNew must succeed before cleanup is armed. A collision belongs to somebody else.
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize);
        string identity = PathUtil.FolderIdentity(temp);
        bool Replaced() => identity.Length != 0 && PathUtil.FolderIdentity(temp) != identity;
        try
        {
            using (stream) write(stream);
            if (Replaced()) throw new IOException($"Temporary output changed before publication: {temp}");
            if (backup != null && File.Exists(destination))
                File.Replace(temp, destination, backup, ignoreMetadataErrors: true);
            else File.Move(temp, destination, overwrite);
        }
        catch
        {
            try { if (!Replaced()) File.Delete(temp); }
            catch (Exception cleanup) { System.Diagnostics.Trace.TraceWarning($"Could not remove {temp}: {cleanup.Message}"); }
            throw;
        }
    }
}
