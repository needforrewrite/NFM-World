using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Moderation;

namespace NFMWorld.Archive.Pages.Moderation;

/// <summary>
/// Asset inventory and review queues for moderators.
/// </summary>
public sealed class AssetsModel(ArchiveDbContext db, FileStorage storage) : ArchivePageModel(db)
{
    public IReadOnlyList<Asset> Rows { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public int? After { get; set; }
    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public AssetType? Type { get; set; }
    [BindProperty(SupportsGet = true)] public AssetReviewStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public bool? Takedown { get; set; }
    [BindProperty(SupportsGet = true)] public bool? Listed { get; set; }

    [BindProperty(Name = "pending", SupportsGet = true)]
    public bool PendingOnly { get; set; }

    [BindProperty(Name = "removed", SupportsGet = true)]
    public bool RemovedOnly { get; set; }
    public int? NextCursor { get; private set; }
    [TempData] public string? ReviewMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        const int page = 50;

        RemovedOnly = RemovedOnly && !PendingOnly;
        var q = Db.Assets.Include(a => a.Owner).Include(a => a.PendingVersion).AsQueryable();
        if (RemovedOnly)
            q = q.Where(a => a.ReviewStatus == AssetReviewStatus.Rejected || a.IsTakedown);

        Query = Query?.Trim();

        if (Query is { Length: > 0 } query)
        {
            if (int.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                q = q.Where(a => a.Id == id);
            else if (query.Length == 64 && query.All(Uri.IsHexDigit))
            {
                var hash = query.ToLowerInvariant();
                q = q.Where(a => a.ContentHash == hash
                                 || (a.PendingVersion != null && a.PendingVersion.ContentHash == hash)
                );
            }
            else
            {
                var pattern = "%" + Sql.LikeEscape(query) + "%";
                var ownerPattern = "%" + Sql.LikeEscape(UsernamePolicy.Normalize(query)) + "%";
                var tagPattern = "%" + Sql.LikeEscape(AssetTags.SearchText(query)) + "%";
                q = q.Where(a => EF.Functions.Like(a.Name, pattern, "\\")
                                 || (a.Owner != null && EF.Functions.Like(a.Owner.UsernameNormalized, ownerPattern, "\\"))
                                 || EF.Functions.Like(a.TagsSearch!, tagPattern, "\\")
                );
            }
        }

        if (Type is { } type)
            q = q.Where(a => a.Type == type);
        if (PendingOnly || Status == AssetReviewStatus.Pending)
            q = q.Where(a => a.ReviewStatus == AssetReviewStatus.Pending || a.PendingVersion != null);
        else if (Status is { } status)
            q = q.Where(a => a.ReviewStatus == status);
        if (Takedown is { } takedown)
            q = q.Where(a => a.IsTakedown == takedown);
        if (Listed is { } listed)
            q = q.Where(a => a.IsPublic == listed);
        if (After is { } cursor)
            q = q.Where(a => a.Id < cursor);

        var rows = await q.OrderByDescending(a => a.Id).Take(page + 1).ToListAsync(HttpContext.RequestAborted);
        NextCursor = rows.Count > page ? rows[page - 1].Id : null;
        Rows = rows.Take(page).ToList();

        return Page();
    }

    public Dictionary<string, string> ListRoute(int? after, int? id = null)
    {
        Dictionary<string, string> route = [];
        if (after is { } cursor)
            route["after"] = cursor.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(Query))
            route["query"] = Query;
        if (Type is { } type)
            route["type"] = type.ToString();

        if (PendingOnly)
            route["pending"] = "true";
        else
        {
            if (RemovedOnly)
                route["removed"] = "true";
            if (Status is { } status)
                route["status"] = status.ToString();
        }

        if (Takedown is { } takedown)
            route["takedown"] = takedown ? "true" : "false";
        if (Listed is { } listed)
            route["listed"] = listed ? "true" : "false";
        if (id is { } assetId)
            route["id"] = assetId.ToString(CultureInfo.InvariantCulture);

        return route;
    }

    public async Task<IActionResult> OnGetReviewFileAsync(int id, string hash)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        var asset = await Db.Assets.Include(a => a.PendingVersion)
            .FirstOrDefaultAsync(a => a.Id == id, HttpContext.RequestAborted);
        var path = asset is null
            ? null
            : asset.PendingVersion is { } pending && string.Equals(pending.ContentHash, hash, StringComparison.Ordinal)
                ? pending.StoragePath
                : string.Equals(asset.ContentHash, hash, StringComparison.Ordinal)
                    ? asset.StoragePath
                    : null;

        if (asset is null || path is null || storage.OpenRead(path) is not { } stream)
            return NotFound();

        var header = new byte[3];
        int length;

        try
        {
            length = await stream.ReadAtLeastAsync(header, header.Length, false, HttpContext.RequestAborted);
            stream.Position = 0;
        }
        catch
        {
            await stream.DisposeAsync();

            throw;
        }

        var extension = length == 3 && header.AsSpan().SequenceEqual("RAD"u8) ? ".radpack" : ".rad";
        Response.Headers.CacheControl = "private, no-store";

        return File(stream, "application/octet-stream", $"{asset.Name}{extension}");
    }

    public Task<IActionResult> OnPostVerifyAsync(int id, string hash)
        => ReviewAsync(id, hash, AssetReviewStatus.Verified);

    public Task<IActionResult> OnPostRejectAsync(int id, string hash)
        => ReviewAsync(id, hash, AssetReviewStatus.Rejected);

    private async Task<IActionResult> ReviewAsync(int id, string hash, AssetReviewStatus status)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        ReviewMessage = await AssetModeration.ReviewAsync(
            Db,
            id,
            hash,
            status,
            Account!,
            storage,
            HttpContext,
            HttpContext.RequestAborted
        )
            ? $"Asset {status.ToString().ToLowerInvariant()}."
            : "The file changed or was removed. Refresh the queue before reviewing it again.";

        return RedirectToPage(ListRoute(After));
    }

    public async Task<IActionResult> OnPostTakedownAsync(int id)
        => await SetAsync(id, isTakedown: true);

    public async Task<IActionResult> OnPostRestoreAsync(int id)
        => await SetAsync(id, isTakedown: false);

    private async Task<IActionResult> SetAsync(int id, bool isTakedown)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        var asset = await Db.Assets.FirstOrDefaultAsync(a => a.Id == id);

        if (asset is null)
            return NotFound();

        await NFMWorld.Archive.Moderation.AssetModeration.SetTakedownAsync(
            Db,
            id,
            isTakedown,
            Account!,
            HttpContext,
            HttpContext.RequestAborted
        );

        return RedirectToPage(ListRoute(After));
    }
}
