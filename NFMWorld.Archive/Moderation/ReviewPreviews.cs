using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Moderation;

internal static class ReviewPreviews
{
    internal static string? PendingHash(Asset asset)
        => asset.PendingVersion?.ContentHash
           ?? (asset.ReviewStatus == AssetReviewStatus.Pending ? asset.ContentHash : null);

    private static IQueryable<Asset> PendingAssets(ArchiveDbContext db) => db.Assets.Where(asset =>
        (asset.ReviewStatus == AssetReviewStatus.Pending || asset.PendingVersion != null)
        && (asset.Type == AssetType.Car
            || asset.Type == AssetType.Stage
            || asset.Type == AssetType.StagePiece
            || asset.Type == AssetType.Wheel
            || asset.Type == AssetType.Skin
            || asset.Type == AssetType.Texture)
    );

    internal static async Task<IResult> ListAsync(
        int? after,
        string? query,
        HttpContext http,
        ArchiveDbContext db,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "private, no-store";

        if (await http.GetUserAsync(db, ct) is not { } account)
            return Results.Unauthorized();
        if (!account.IsModerator)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        const int pageSize = 30;
        var pending = PendingAssets(db);
        if (after is { } cursor)
            pending = pending.Where(asset => asset.Id < cursor);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var search = query.Trim();
            var pattern = "%" + Sql.LikeEscape(search) + "%";
            var ownerPattern = "%" + Sql.LikeEscape(UsernamePolicy.Normalize(search)) + "%";
            var id = int.TryParse(search, out var parsed) ? parsed : 0;
            pending = pending.Where(asset => asset.Id == id
                                             || EF.Functions.Like(asset.Name, pattern, "\\")
                                             || (asset.Owner != null
                                                 && EF.Functions.Like(
                                                     asset.Owner.UsernameNormalized,
                                                     ownerPattern,
                                                     "\\"
                                                 ))
            );
        }

        var rows = await pending.OrderByDescending(asset => asset.Id).Take(pageSize + 1)
            .Select(asset => new
            {
                asset.Id,
                asset.Name,
                asset.Type,
                Owner = asset.Owner == null ? null : asset.Owner.Username,
                ContentHash = asset.PendingVersion == null ? asset.ContentHash : asset.PendingVersion.ContentHash,
                SizeBytes = asset.PendingVersion == null ? asset.SizeBytes : asset.PendingVersion.SizeBytes,
                IsReplacement = asset.PendingVersion != null
            })
            .ToListAsync(ct);

        return Results.Ok(new
        {
            Items = rows.Take(pageSize).Select(row => new
            {
                row.Id, row.Name, row.Owner, row.ContentHash, row.SizeBytes, row.IsReplacement,
                Type = row.Type.ToString()
            }),
            NextCursor = rows.Count > pageSize ? (int?)rows[pageSize - 1].Id : null
        });
    }

    internal static async Task<IResult> ContentAsync(
        int id,
        string hash,
        HttpContext http,
        ArchiveDbContext db,
        FileStorage storage,
        CancellationToken ct
    )
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";

        if (await http.GetUserAsync(db, ct) is not { IsModerator: true })
            return Results.NotFound();

        var asset = await PendingAssets(db).Include(asset => asset.PendingVersion)
            .FirstOrDefaultAsync(asset => asset.Id == id, ct);

        if (asset is null
            || PendingHash(asset) != hash
            || (asset.PendingVersion?.SizeBytes ?? asset.SizeBytes) is <= 0
                or > RadpackLimits.MaxCompressedBytes + RadpackCipher.Overhead)
            return Results.NotFound();

        if (storage.OpenRead(asset.PendingVersion?.StoragePath ?? asset.StoragePath) is not { } stream)
            return Results.NotFound();

        if (stream.Length is <= 0 or > RadpackLimits.MaxCompressedBytes + RadpackCipher.Overhead)
        {
            await stream.DisposeAsync();

            return Results.NotFound();
        }

        return Results.File(stream, "application/octet-stream");
    }
}
