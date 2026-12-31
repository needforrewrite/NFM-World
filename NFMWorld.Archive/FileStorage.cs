using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive;

/// <summary>
/// Content-addressed file storage. Every file is named by its SHA-256 (<see cref="ContentHashes.OfAsset"/>), so identical uploads
/// collapse to one file and there is nothing in a path that came from user input: no traversal,
/// no encoding surprises, no length tricks.
/// </summary>
public sealed class FileStorage(string root, bool encryptAssets = false)
{
    private readonly string _root = Path.GetFullPath(root);
    private readonly object _thumbnailLock = new();

    public string Root => _root;

    /// <summary>Copies a submitted stream into storage and returns its hash and relative path.</summary>
    public async Task<(string Hash, string RelativePath, long Size)> PutAsync(
        Stream source,
        long maxBytes,
        CancellationToken ct
    )
    {
        var incoming = Path.Combine(_root, "incoming");
        Directory.CreateDirectory(incoming);
        var temp = Path.Combine(incoming, Guid.NewGuid().ToString("N"));

        string hash;
        long size;

        try
        {
            await using (var file = File.Create(temp))
            {
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                size = 0;
                int read;

                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    size += read;

                    if (size > maxBytes)
                        throw new InvalidDataException($"Upload exceeds {maxBytes} bytes");
                    hasher.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            }

            hash = await HashZstdRadpackAsync(temp, ct) ?? hash;
        }
        catch
        {
            File.Delete(temp);

            throw;
        }

        var relative = Path.Combine(hash[..2], hash);
        var destination = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        // Two uploads of the same bytes race here; whoever loses the rename discards its copy.

        try
        {
            File.Move(temp, destination);
        }
        catch (IOException) when (File.Exists(destination))
        {
            File.Delete(temp);
            // The stored copy may be compressed differently, and may be sealed.
            await using var stored = File.OpenRead(destination);
            var head = new byte[4];
            await stored.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
            size = stored.Length - (RadpackCipher.IsEncrypted(head) ? RadpackCipher.Overhead : 0);
        }

        return (hash, relative.Replace('\\', '/'), size);
    }

    /// <summary>
    /// <see cref="ContentHashes.OfAsset"/> for a stored file, streamed because the upload is not
    /// validated yet. Null for anything that is not an intact zstd radpack.
    /// </summary>
    private static async Task<string?> HashZstdRadpackAsync(string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        var head = new byte[RadpackSerializer.ZstdHeaderSize];
        await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);

        if (!RadpackSerializer.IsZstd(head))
            return null;

        long left = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));

        if (left is < 0 or > RadpackLimits.MaxDecompressedBytes)
            return null;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(head, 0, 4);
        var buffer = new byte[81920];

        try
        {
            await using var body = new ZstandardStream(file, CompressionMode.Decompress);
            int read;

            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                left -= read;

                if (left < 0)
                    return null;
                hasher.AppendData(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }

        return left == 0 ? Convert.ToHexStringLower(hasher.GetHashAndReset()) : null;
    }

    /// <summary>Copies stored bytes in, for content the server produced itself.</summary>
    public async Task<(string Hash, string RelativePath, long Size)> PutAsync(
        ReadOnlyMemory<byte> data,
        CancellationToken ct
    )
    {
        using var stream = new MemoryStream(data.ToArray(), writable: false);

        return await PutAsync(stream, data.Length, ct);
    }

    /// <summary>
    /// Encrypts a stored radpack in place when the archive is set to. The file keeps its name, the
    /// hash of the plain bytes. False when nothing changed.
    /// </summary>
    public async Task<bool> SealAssetAsync(string relativePath, CancellationToken ct)
    {
        if (!encryptAssets)
            return false;

        var full = Resolve(relativePath);
        byte[] plain;

        try
        {
            plain = await File.ReadAllBytesAsync(full, ct);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }

        // Legacy .rad text stays as it is.
        if (!plain.AsSpan().StartsWith("RAD"u8))
            return false;

        var temp = full + "." + Guid.NewGuid().ToString("N");

        try
        {
            await File.WriteAllBytesAsync(temp, RadpackCipher.Seal(plain), ct);

            lock (_thumbnailLock)
            {
                if (!File.Exists(full))
                    return false;

                File.Move(temp, full, overwrite: true);

                return true;
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public Stream? OpenRead(string relativePath)
    {
        var full = Resolve(relativePath);

        try
        {
            return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public bool Exists(string relativePath) => File.Exists(Resolve(relativePath));

    public void Delete(string relativePath)
    {
        var full = Resolve(relativePath);

        lock (_thumbnailLock)
        {
            if (File.Exists(full))
                File.Delete(full);

            var directory = Path.GetDirectoryName(full)!;

            if (Directory.Exists(directory))
            {
                foreach (var image in Directory.EnumerateFiles(directory, Path.GetFileName(full) + ".thumb-*.webp"))
                    File.Delete(image);
            }
        }
    }

    internal Stream? OpenThumbnail(string imagePath)
    {
        try
        {
            return new FileStream(Resolve(imagePath), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal async Task<bool> PutThumbnailAsync(
        string assetPath,
        string imagePath,
        byte[] bytes,
        CancellationToken ct,
        bool overwrite = false
    )
    {
        var source = Resolve(assetPath);
        var destination = Resolve(imagePath);

        if (!File.Exists(source) || !overwrite && File.Exists(destination))
            return false;

        var temp = destination + "." + Guid.NewGuid().ToString("N");

        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);

            lock (_thumbnailLock)
            {
                if (!File.Exists(source) || !overwrite && File.Exists(destination))
                    return false;
                File.Move(temp, destination, overwrite);

                return true;
            }
        }
        catch (IOException) when (!overwrite && File.Exists(destination))
        {
            return false;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal void DeleteThumbnail(string relativePath)
    {
        lock (_thumbnailLock)
        {
            var path = Resolve(relativePath);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    /// <summary>
    /// Deletes only when no row still references the path. Storage is content-addressed, so
    /// identical uploads share one file; a blind delete on a rejected or replaced upload would
    /// take the file out from under every other row pointing at it.
    /// </summary>
    public async Task DeleteIfUnreferencedAsync(
        string relativePath,
        ArchiveDbContext db,
        CancellationToken ct
    )
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct)
            : null;
        var referenced = await db.TimeTrials.AnyAsync(t => t.StoragePath == relativePath, ct)
                         || await db.Assets.AnyAsync(a => a.StoragePath == relativePath, ct)
                         || await db.AssetPendingVersions.AnyAsync(v => v.StoragePath == relativePath, ct)
                         || await db.StockAssets.AnyAsync(a => a.StoragePath == relativePath, ct)
                         || await db.RaceAssetLeases.AnyAsync(lease => lease.StoragePath == relativePath, ct)
                         || await db.Users.AnyAsync(u => u.AvatarStoragePath == relativePath, ct);
        if (!referenced)
            Delete(relativePath);

        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Resolves a relative path inside the root, refusing anything that escapes it. Paths stored
    /// in the database are server-generated, but this is the one place a bad row could become an
    /// arbitrary-file read.
    /// </summary>
    private string Resolve(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relativePath));

        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException($"Storage path escapes the root: {relativePath}");

        return full;
    }
}
