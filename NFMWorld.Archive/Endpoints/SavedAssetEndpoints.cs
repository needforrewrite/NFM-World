using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Endpoints;

public static class SavedAssetEndpoints
{
    internal const string SaveCountHeader = "X-Asset-Save-Count";
    private const int BrowsePageSize = 24;
    private const int SavedPageSize = 100;

    public static void MapSavedAssetEndpoints(this WebApplication app)
    {
        var assets = app.MapGroup("/assets").RequireCors(CorsPolicies.CrossOrigin);
        assets.MapGet("/browse", BrowseAsync);
        assets.MapGet("/thumbnail/{id:int}/{hash}/{revision:int}.png", AssetThumbnails.ServeGameAsync);
        assets.MapGet("/saved", ListAsync);
        assets.MapPut("/saved/{id:int}", SaveAsync);
        assets.MapPatch("/saved/{id:int}", CategorizeAsync);
        assets.MapDelete("/saved/{id:int}", RemoveAsync);
    }

    private static async Task<IResult> BrowseAsync(
        HttpContext http,
        ArchiveDbContext db,
        AssetThumbnails thumbnails,
        ArchiveOptions options,
        string? query,
        string? type,
        string? sort,
        string? time,
        int? page,
        CancellationToken ct
    )
    {
        if (!TryType(type, out var kind))
            return Results.BadRequest(new { error = "Unknown asset type." });

        var (search, author) = AssetSearch.Parse(query, null);
        var sortOrder = AssetBrowse.Sort(sort);
        var catalog = db.Assets.Listed().AsNoTracking().Filter(search, author)
            .InTimeFrame(sortOrder, AssetBrowse.TimeFrame(time), DateTimeOffset.UtcNow);
        if (kind is { } filter)
            catalog = catalog.Where(asset => asset.Type == filter);

        var count = await catalog.CountAsync(ct);
        var pages = Math.Max(1, (count + BrowsePageSize - 1) / BrowsePageSize);
        var current = Math.Clamp(page ?? 1, 1, pages);
        var rows = await catalog.SortBy(sortOrder).Skip((current - 1) * BrowsePageSize).Take(BrowsePageSize)
            .Include(asset => asset.Owner).ToListAsync(ct);

        http.Response.Headers.CacheControl = "private, no-store";
        var account = await BearerAccountAsync(http, db, ct);
        var ids = rows.Select(asset => asset.Id).ToArray();
        var saved = account is null
            ? new Dictionary<int, string>()
            : await db.SavedAssets.Where(entry => entry.UserId == account.Id && ids.Contains(entry.AssetId))
                .ToDictionaryAsync(entry => entry.AssetId, entry => entry.Category, ct);
        var saveCounts = await SavedAsset.CountByAssetAsync(db, ids, ct);
        var comments = await ArchiveSettings.ReadCommentsEnabledAsync(db, ct);

        return Results.Ok(new
        {
            page = current,
            pages,
            count,
            items = rows.Select(asset => new
            {
                asset = AssetEndpoints.ToInfo(asset, comments),
                saveCount = saveCounts.GetValueOrDefault(asset.Id),
                category = saved.GetValueOrDefault(asset.Id),
                thumbnailRevision = thumbnails.StoredRevision(asset),
                previewUrl = AssetPreview.Url(options, asset.Type, asset.ContentHash)
            })
        });
    }

    private static async Task<IResult> ListAsync(
        HttpContext http,
        ArchiveDbContext db,
        AssetThumbnails thumbnails,
        string? type,
        int? after,
        CancellationToken ct
    )
    {
        if (await BearerAccountAsync(http, db, ct) is not { } account)
            return Results.Unauthorized();
        if (!TryType(type, out var kind))
            return Results.BadRequest(new { error = "Unknown asset type." });

        http.Response.Headers.CacheControl = "private, no-store";
        var catalog = db.Assets.Listed().Where(asset => asset.IsValidated);
        if (kind is { } filter)
            catalog = catalog.Where(asset => asset.Type == filter);

        var saved = db.SavedAssets.AsNoTracking().Where(entry => entry.UserId == account.Id);
        if (after is { } cursor)
            saved = saved.Where(entry => entry.AssetId < cursor);

        var rows = await saved.Where(entry => catalog.Any(asset => asset.Id == entry.AssetId))
            .OrderByDescending(entry => entry.AssetId).Take(SavedPageSize + 1)
            .Include(entry => entry.Asset).ThenInclude(asset => asset.Owner).ToListAsync(ct);
        var comments = await ArchiveSettings.ReadCommentsEnabledAsync(db, ct);
        var items = rows.Take(SavedPageSize).Select(entry => new
        {
            asset = AssetEndpoints.ToInfo(entry.Asset, comments),
            entry.Category,
            thumbnailRevision = thumbnails.StoredRevision(entry.Asset)
        }).ToArray();

        return Results.Ok(new { items, nextCursor = rows.Count > SavedPageSize ? items[^1].asset.Id : (int?)null });
    }

    private static async Task<IResult> SaveAsync(HttpContext http, ArchiveDbContext db, int id, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } account)
            return Results.Unauthorized();

        var verified = (int)AssetReviewStatus.Verified;
        var legacy = (int)AssetReviewStatus.Legacy;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO "SavedAssets" ("UserId", "AssetId", "Category")
             SELECT {account.Id}, "Id", '' FROM "Assets"
             WHERE "Id" = {id} AND "IsPublic" AND NOT "IsTakedown" AND "IsValidated"
               AND "ReviewStatus" IN ({verified}, {legacy})
               AND "Type" IN ({AssetKinds.Car}, {AssetKinds.Stage}, {AssetKinds.StagePiece}, {AssetKinds.Wheel}, {AssetKinds.Skin}, {AssetKinds.Texture}, {AssetKinds.Campaign})
               AND EXISTS (SELECT 1 FROM "Users" WHERE "Id" = {account.Id} AND "DeletedAt" IS NULL)
             ON CONFLICT ("UserId", "AssetId") DO NOTHING
             """,
            ct
        );

        if (changed == 0 && !await db.SavedAssets.AnyAsync(entry => entry.UserId == account.Id && entry.AssetId == id, ct))
            return Results.NotFound(new { error = "This asset is unavailable to save." });

        return await SavedAssetChangedAsync(http, db, id, ct);
    }

    private static async Task<IResult> CategorizeAsync(
        HttpContext http,
        ArchiveDbContext db,
        int id,
        string? category,
        CancellationToken ct
    )
    {
        if (await BearerAccountAsync(http, db, ct) is not { } account)
            return Results.Unauthorized();

        category = category?.Trim() ?? "";

        if (category.Length > SavedAsset.MaxCategoryLength || category.Any(char.IsControl))
            return Results.BadRequest(new { error = "Enter a category name of up to 40 characters." });

        var changed = await db.SavedAssets
            .Where(entry => entry.UserId == account.Id && entry.AssetId == id && entry.Asset.Type == AssetType.Car)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.Category, category), ct);

        return changed > 0 ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> RemoveAsync(HttpContext http, ArchiveDbContext db, int id, CancellationToken ct)
    {
        if (await BearerAccountAsync(http, db, ct) is not { } account)
            return Results.Unauthorized();

        await db.SavedAssets.Where(entry => entry.UserId == account.Id && entry.AssetId == id).ExecuteDeleteAsync(ct);

        return await SavedAssetChangedAsync(http, db, id, ct);
    }

    private static async Task<IResult> SavedAssetChangedAsync(HttpContext http, ArchiveDbContext db, int id, CancellationToken ct)
    {
        var count = await db.Assets.Listed().Where(asset => asset.Id == id)
            .Select(asset => (int?)db.SavedAssets.Count(entry => entry.AssetId == asset.Id))
            .SingleOrDefaultAsync(ct);
        if (count is { } saveCount)
            http.Response.Headers[SaveCountHeader] = saveCount.ToString(CultureInfo.InvariantCulture);

        return Results.NoContent();
    }

    private static Task<User?> BearerAccountAsync(HttpContext http, ArchiveDbContext db, CancellationToken ct)
        => string.IsNullOrEmpty(AuthEndpoints.BearerToken(http))
            ? Task.FromResult<User?>(null)
            : http.GetUserAsync(db, ct);

    private static bool TryType(string? type, out AssetType? kind)
    {
        kind = null;

        if (string.IsNullOrWhiteSpace(type))
            return true;
        if (!AssetKinds.TryParseName(type, out var parsed))
            return false;
        kind = (AssetType)parsed;

        return true;
    }
}
