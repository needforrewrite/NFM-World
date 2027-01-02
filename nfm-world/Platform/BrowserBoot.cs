// LLM maintained.
//
// What replaces the filesystem in the browser before the game mounts anything.
//
// BackendGameSparker.Load mounts a directory for the app's own data, and Directory.GetCurrentDirectory
// and friends return MEMFS paths that are empty here - there is no install directory in a page.
// So on browser the assets come from a zip fetched from the site instead, mounted through the
// same IVirtualFileSystem seam the game already reads through, and the write destination moves
// into MEMFS so config and saved time trials still work.
//
// Writes only live in MEMFS, which dies with the page, so the browser head snapshot-syncs the
// write root to IndexedDB around the game: it preloads every persisted file into the write root
// before boot (RestoreWriteFile) and drains changes out of it while playing (DrainWriteDelta),
// which the head pushes back to the browser. That is what makes a refresh keep settings, account,
// paint, time trials and the archive cache instead of blackholing them.
//
// The caller decides which files are in the archive - see the publish target in
// NFMWorld.Browser.csproj. Music is deliberately separate: it is ~90% of the data tree and is
// fetched per track rather than up front.


using NFMWorld.PhysicsFS;
using NFMWorldLibrary;

namespace NFMWorld.Platform;

/// <summary>Browser-only data mounting, called from the browser head before the game boots.</summary>
public static class BrowserBoot
{
    /// <summary>
    /// Where writable state goes. MEMFS, so it behaves like a disk for the duration of the page;
    /// the browser head mirrors it into IndexedDB so it survives a reload.
    /// </summary>
    private const string WriteRoot = "/tmp/nfmw";

    /// <summary>Files as last synced to IndexedDB: write-root-relative path to (length, mtime ticks).</summary>
    private static readonly Dictionary<string, (long Length, long MtimeTicks)> Persisted = [];

    private static readonly Dictionary<string, (long Length, long MtimeTicks)> InFlightWrites = [];
    private static readonly HashSet<string> InFlightDeletes = [];

    /// <summary>
    /// Mounts the boot archive's entries into the game's VFS and points writes at MEMFS.
    /// </summary>
    /// <param name="zipBytes">
    /// The whole boot archive. Fetched by the caller, which is also what lets a failing download
    /// surface as a page-level error rather than a partially mounted filesystem.
    /// </param>
    public static void Mount(byte[] zipBytes)
    {
        // MountZip(Memory) rather than a path: the archive only ever exists as bytes in memory.
        TheVFS.VFS.MountZip(zipBytes);

        TheVFS.VFS.MountWriteDestination(WriteRoot);
        InFlightWrites.Clear();
        InFlightDeletes.Clear();
    }

    /// <summary>
    /// Installs the music mount: entries served from the music archive over the network, on demand.
    /// The read is synchronous because the browser's range fetch is (see http.js) - the game is
    /// paused while a track loads, so blocking here costs a frame rather than a hang.
    /// </summary>
    /// <param name="readEntry">Reads one entry of the music archive, or returns null when absent.</param>
    /// <param name="listPaths">Lists archive entries without fetching their contents.</param>
    public static void MountMusic(Func<string, byte[]?> readEntry, Func<IEnumerable<string>>? listPaths = null)
    {
        TheVFS.VFS.Mount(new FetchFileSystem(readEntry, listPaths: listPaths));
    }

    /// <summary>
    /// Whether the state written by <see cref="Mount"/> can be expected to survive a reload.
    /// True: the head snapshot-syncs the write root to IndexedDB (see file header).
    /// </summary>
    public static bool IsWritePersistent => true;

    /// <summary>Writes one persisted file back into the write root before the game boots.</summary>
    public static void RestoreWriteFile(string relativePath, byte[] bytes)
    {
        RestoreWriteFile(WriteRoot, Persisted, relativePath, bytes);
    }

    /// <summary>
    /// The write-root changes since the last drain: new/changed files with their bytes, and the
    /// relative paths that vanished. The browser head pushes both into IndexedDB.
    /// </summary>
    public static (List<(string Path, byte[] Bytes)> Written, List<string> Deleted) DrainWriteDelta()
        => DrainWriteDelta(WriteRoot, Persisted, InFlightWrites, InFlightDeletes);

    /// <summary>Confirms one write sent to IndexedDB; a failed write is retried by the next drain.</summary>
    public static void AcknowledgeWrite(string relativePath, bool success)
    {
        if (!InFlightWrites.Remove(relativePath, out var stamp) || !success)
            return;

        Persisted[relativePath] = stamp;
    }

    /// <summary>Confirms one delete sent to IndexedDB; a failed delete is retried by the next drain.</summary>
    public static void AcknowledgeDelete(string relativePath, bool success)
    {
        if (!InFlightDeletes.Remove(relativePath) || !success)
            return;

        Persisted.Remove(relativePath);
    }

    internal static void RestoreWriteFile(
        string root,
        Dictionary<string, (long Length, long MtimeTicks)> persisted,
        string relativePath,
        byte[] bytes
    )
    {
        var full = FullWritePath(root, relativePath);

        if (full is null)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        persisted[Relative(root, full)] = (bytes.LongLength, File.GetLastWriteTimeUtc(full).Ticks);
    }

    internal static (List<(string Path, byte[] Bytes)> Written, List<string> Deleted) DrainWriteDelta(
        string root,
        Dictionary<string, (long Length, long MtimeTicks)> persisted,
        Dictionary<string, (long Length, long MtimeTicks)>? inFlightWrites = null,
        HashSet<string>? inFlightDeletes = null
    )
    {
        var written = new List<(string Path, byte[] Bytes)>();
        var seen = new HashSet<string>();

        if (Directory.Exists(root))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);

                // Atomic and content-cache temp files are mid-write noise; the rename carries the state.
                if (name.Contains(".tmp-", StringComparison.Ordinal)
                    || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    continue;

                var relative = Relative(root, file);
                seen.Add(relative);

                if (inFlightWrites?.ContainsKey(relative) == true
                    || inFlightDeletes?.Contains(relative)
                    == true)
                    continue;

                var stamp = (new FileInfo(file).Length, File.GetLastWriteTimeUtc(file).Ticks);

                if (persisted.TryGetValue(relative, out var known) && known == stamp)
                    continue;

                if (inFlightWrites is null)
                    persisted[relative] = stamp;
                else
                    inFlightWrites[relative] = stamp;

                written.Add((relative, File.ReadAllBytes(file)));
            }
        }

        var deleted = persisted.Keys
            .Where(path => !seen.Contains(path)
                           && inFlightWrites?.ContainsKey(path)
                           != true
                           && inFlightDeletes?.Contains(path)
                           != true
            )
            .ToList();

        foreach (var path in deleted)
        {
            if (inFlightDeletes is null)
                persisted.Remove(path);
            else
                inFlightDeletes.Add(path);
        }

        return (written, deleted);
    }

    private static string Relative(string root, string fullPath)
        => Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    /// <summary>The absolute write-root path for a persisted relative path, or null if it escapes.</summary>
    private static string? FullWritePath(string root, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');

        if (normalized.Length == 0)
            return null;

        var full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var relative = Path.GetRelativePath(root, full);

        if (Path.IsPathRooted(relative)
            || relative == ".."
            || relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal
            ))
            return null;

        return full;
    }
}
