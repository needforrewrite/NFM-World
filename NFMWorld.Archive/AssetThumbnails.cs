using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

public sealed class AssetThumbnails(FileStorage storage)
{
    public const int StageRevision = 2;
    public const int MaxBytes = 64 * 1024;
    internal const int BaseRevision = 1;

    public int? StoredRevision(Asset asset)
    {
        if (AssetPreview.Mode(asset.Type) is null)

            return null;

        if (asset.Type == AssetType.Stage && storage.Exists(PathFor(asset.StoragePath, StageRevision)))

            return StageRevision;

        return storage.Exists(PathFor(asset.StoragePath, BaseRevision)) ? BaseRevision : null;
    }

    public string? Url(Asset asset) => StoredRevision(asset) is { } revision
        ? $"/browse/thumbnails/{asset.Id}/{asset.ContentHash}/{revision}.webp"
        : null;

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

        if (revision is not (BaseRevision or StageRevision))

            return Results.NotFound();

        var asset = await db.Assets.Listed().AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == id && row.ContentHash == hash, ct);

        if (asset is null || AssetPreview.Mode(asset.Type) is null
            || revision == StageRevision && asset.Type != AssetType.Stage
            || storage.OpenThumbnail(PathFor(asset.StoragePath, revision)) is not { } image)

            return Results.NotFound();

        http.Response.Headers.CacheControl = "private, no-cache";

        return Results.File(image, "image/webp", entityTag: new EntityTagHeaderValue($"\"{hash}-{revision}\""));
    }
}
