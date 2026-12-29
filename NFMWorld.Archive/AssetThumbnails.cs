using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using NFMWorld.Archive.Data;
using SkiaSharp;

namespace NFMWorld.Archive;

public sealed class AssetThumbnails(FileStorage storage)
{
    public const int StageRevision = 2;
    internal const int CustomStageRevision = 3;
    public const int MaxBytes = 64 * 1024;
    internal const int BaseRevision = 1;

    public int? StoredRevision(Asset asset)
    {
        if (AssetPreview.Mode(asset.Type) is null)
            return null;

        if (asset.Type == AssetType.Stage)
        {
            if (HasCustomStage(asset))
                return CustomStageRevision;
            if (storage.Exists(PathFor(asset.StoragePath, StageRevision)))
                return StageRevision;
        }

        return storage.Exists(PathFor(asset.StoragePath, BaseRevision)) ? BaseRevision : null;
    }

    public string? Url(Asset asset) => StoredRevision(asset) is { } revision
        ? $"/browse/thumbnails/{asset.Id}/{asset.ContentHash}/{revision}.webp"
        : null;

    public Stream? OpenStored(Asset asset)
    {
        if (StoredRevision(asset) is not { } revision)
            return null;

        return storage.OpenThumbnail(revision == CustomStageRevision
            ? CustomPath(asset)
            : PathFor(asset.StoragePath, revision));
    }

    internal Task SaveAsync(Asset asset, byte[] webp, int stageRevision, CancellationToken ct)
    {
        if (webp.Length is < 12 or > MaxBytes
            || !webp.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !webp.AsSpan(8, 4).SequenceEqual("WEBP"u8))
            throw new InvalidDataException("Invalid WebP thumbnail.");

        var revision = asset.Type == AssetType.Stage && stageRevision == StageRevision ? StageRevision : BaseRevision;

        return storage.PutThumbnailAsync(asset.StoragePath, PathFor(asset.StoragePath, revision), webp, ct);
    }

    internal static string PathFor(string assetPath, int revision) => $"{assetPath}.thumb-{revision}.webp";

    private static string CustomPath(Asset asset) => $"{asset.StoragePath}.thumb-custom-{asset.Id}.webp";

    public bool HasCustomStage(Asset asset)
        => asset.Type == AssetType.Stage && storage.Exists(CustomPath(asset));

    internal Stream? OpenCustomStage(Asset asset) => storage.OpenThumbnail(CustomPath(asset));

    internal Task<bool> SaveCustomStageAsync(Asset asset, byte[] webp, CancellationToken ct)
        => storage.PutThumbnailAsync(asset.StoragePath, CustomPath(asset), webp, ct, overwrite: true);

    internal void ResetCustomStage(Asset asset) => storage.DeleteThumbnail(CustomPath(asset));

    internal static bool IsCustomStageImage(ReadOnlySpan<byte> webp)
    {
        if (webp.Length is < 30 or > MaxBytes
            || !webp[..4].SequenceEqual("RIFF"u8)
            || !webp[8..16].SequenceEqual("WEBPVP8 "u8))
            return false;

        var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(webp[16..]);
        var frameTag = BinaryPrimitives.ReadUInt32LittleEndian(webp[20..]) & 0x00ffffff;

        return BinaryPrimitives.ReadUInt32LittleEndian(webp[4..]) == webp.Length - 8
               && chunkSize >= 10
               && chunkSize <= MaxBytes
               && chunkSize + (chunkSize & 1u) == webp.Length - 20
               && (frameTag & 17u) == 16u
               && (frameTag >> 5) <= chunkSize - 10
               && webp[23] == 0x9d
               && webp[24] == 0x01
               && webp[25] == 0x2a
               && BinaryPrimitives.ReadUInt16LittleEndian(webp[26..]) == 480
               && BinaryPrimitives.ReadUInt16LittleEndian(webp[28..]) == 270;
    }

    public static async Task<IResult> ServeAsync(
        int id,
        string hash,
        int revision,
        ArchiveDbContext db,
        FileStorage storage,
        HttpContext http,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "no-store";

        var image = await OpenListedAsync(id, hash, revision, db, storage, ct);

        if (image is null)
            return Results.NotFound();

        http.Response.Headers.CacheControl = "private, no-cache";

        if (revision == CustomStageRevision)
        {
            await using var custom = image;
            var bytes = new byte[custom.Length];
            await custom.ReadExactlyAsync(bytes, ct);
            var etag = Convert.ToHexStringLower(SHA256.HashData(bytes));

            return Results.File(bytes, "image/webp", entityTag: new EntityTagHeaderValue($"\"{etag}\""));
        }

        return Results.File(image, "image/webp", entityTag: new EntityTagHeaderValue($"\"{hash}-{revision}\""));
    }

    public static async Task<IResult> ServeGameAsync(
        int id,
        string hash,
        int revision,
        ArchiveDbContext db,
        FileStorage storage,
        HttpContext http,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "private, no-store";
        await using var image = await OpenListedAsync(id, hash, revision, db, storage, ct);

        if (image is null)
            return Results.NotFound();

        using var codec = SKCodec.Create(image);

        if (codec is null
            || codec.EncodedFormat != SKEncodedImageFormat.Webp
            || codec.Info.Width is < 1 or > 1024 || codec.Info.Height is < 1 or > 1024)
            return Results.NotFound();

        using var bitmap = SKBitmap.Decode(codec);
        using var png = bitmap?.Encode(SKEncodedImageFormat.Png, 100);

        return png is null ? Results.NotFound() : Results.File(png.ToArray(), "image/png");
    }

    private static async Task<Stream?> OpenListedAsync(
        int id,
        string hash,
        int revision,
        ArchiveDbContext db,
        FileStorage storage,
        CancellationToken ct
    )
    {
        if (revision is not (BaseRevision or StageRevision or CustomStageRevision))
            return null;

        var asset = await db.Assets.Listed().AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == id && row.ContentHash == hash, ct);

        if (asset is null
            || AssetPreview.Mode(asset.Type) is null
            || revision != BaseRevision && asset.Type != AssetType.Stage)
            return null;

        return storage.OpenThumbnail(revision == CustomStageRevision
            ? CustomPath(asset)
            : PathFor(asset.StoragePath, revision));
    }
}
