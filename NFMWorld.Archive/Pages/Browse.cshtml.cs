using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed class BrowseModel(ArchiveDbContext db, ArchiveOptions options, AssetThumbnails thumbnails) : ArchivePageModel(db)
{
    private const int PageSize = 24;

    [BindProperty(SupportsGet = true)] public string? Query { get; set; }
    [BindProperty(SupportsGet = true)] public string? Author { get; set; }
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    public IReadOnlyList<Asset> Assets { get; private set; } = [];
    public int CurrentPage { get; private set; }
    public int TotalPages { get; private set; }
    public int TotalAssets { get; private set; }
    private int Offset => (CurrentPage - 1) * PageSize;
    public int FirstResult => Offset + 1;
    public int LastResult => Offset + Assets.Count;

    /// <summary>Where the browser build shows an upload, or null when it has no 3D view.</summary>
    public string? PreviewUrl(Asset asset) => AssetPreview.Url(options, asset.Type, asset.ContentHash);

    public string? ThumbnailUrl(Asset asset) => thumbnails.Url(asset);
    public bool HasCustomThumbnail(Asset asset) => thumbnails.HasCustomStage(asset);

    public async Task<IActionResult> OnGetAsync()
    {
        await ResolveAccountAsync();

        (Query, Author) = AssetSearch.Parse(Query, Author);

        var q = Db.Assets.Listed().AsNoTracking();

        if (!string.IsNullOrWhiteSpace(Author))
            q = q.AuthoredBy(Author);

        if (!string.IsNullOrWhiteSpace(Query))
        {
            var pattern = "%" + Sql.LikeEscape(Query.Trim()) + "%";
            var tagPattern = "%" + Sql.LikeEscape(AssetTags.SearchText(Query.Trim())) + "%";
            q = q.Where(a => EF.Functions.Like(a.Name, pattern, "\\")
                             || EF.Functions.Like(a.TagsSearch!, tagPattern, "\\")
            );
        }

        if (!string.IsNullOrWhiteSpace(Type) && Enum.TryParse<AssetType>(Type, true, out var parsed))
            q = q.Where(a => a.Type == parsed);

        var cancellationToken = HttpContext.RequestAborted;

        if (After is { } after)
        {
            var newerCount = await q.CountAsync(a => a.Id >= after, cancellationToken);

            return RedirectToPage(
                "/Browse",
                new { p = newerCount / PageSize + 1, query = Query, type = Type, author = Author }
            );
        }

        TotalAssets = await q.CountAsync(cancellationToken);
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)TotalAssets / PageSize));
        CurrentPage = Math.Clamp(PageNumber, 1, TotalPages);

        // By id, not CreatedAt: SQLite cannot ORDER BY a DateTimeOffset, and insertion order is
        // creation order for assets. Ordering it in LINQ to Objects would load the whole table.
        Assets = await q.OrderByDescending(a => a.Id).Skip(Offset).Take(PageSize)
            .Include(a => a.Owner)
            .ToListAsync(cancellationToken);

        return Page();
    }
}
