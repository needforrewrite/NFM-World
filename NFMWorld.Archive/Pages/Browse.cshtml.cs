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
    [BindProperty(SupportsGet = true)] public string? Sort { get; set; }

    [BindProperty(Name = "time", SupportsGet = true)]
    public string? Time { get; set; }
    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public AssetSort SortOrder { get; private set; } = AssetSort.Recent;
    public AssetTimeFrame TimeFrame { get; private set; } = AssetTimeFrame.All;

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

        var (text, author) = AssetSearch.Parse(Query, Author);
        Query = text ?? (author is null ? null : "@" + author);
        Author = text is null ? null : author;
        SortOrder = AssetBrowse.Sort(Sort);
        TimeFrame = AssetBrowse.TimeFrame(Time);

        var q = Db.Assets.Listed().AsNoTracking();

        if (author is not null)
            q = q.AuthoredBy(author);

        if (text is not null)
        {
            var pattern = "%" + Sql.LikeEscape(text) + "%";
            var tagPattern = "%" + Sql.LikeEscape(AssetTags.SearchText(text)) + "%";
            q = q.Where(a => EF.Functions.Like(a.Name, pattern, "\\")
                             || EF.Functions.Like(a.TagsSearch!, tagPattern, "\\")
            );
        }

        if (!string.IsNullOrWhiteSpace(Type) && Enum.TryParse<AssetType>(Type, true, out var parsed))
            q = q.Where(a => a.Type == parsed);

        // "Top Rated All Time" deliberately ignores the window, as its label says.
        if (SortOrder != AssetSort.TopRated && TimeFrame != AssetTimeFrame.All)
        {
            var cutoff = AssetBrowse.CutoffUnixMs(TimeFrame, DateTimeOffset.UtcNow);
            q = SortOrder == AssetSort.Updated
                ? q.Where(a => a.UpdatedAtUnixMs >= cutoff)
                : q.Where(a => a.CreatedAtUnixMs >= cutoff);
        }

        var cancellationToken = HttpContext.RequestAborted;

        if (After is { } after)
        {
            var newerCount = await q.CountAsync(a => a.Id >= after, cancellationToken);

            return RedirectToPage(
                "/Browse",
                new
                {
                    p = newerCount / PageSize + 1, query = Query, type = Type, author = Author,
                    sort = Sort, time = Time
                }
            );
        }

        TotalAssets = await q.CountAsync(cancellationToken);
        TotalPages = Math.Max(1, (int)Math.Ceiling((double)TotalAssets / PageSize));
        CurrentPage = Math.Clamp(PageNumber, 1, TotalPages);

        Assets = await q.SortBy(SortOrder).Skip(Offset).Take(PageSize)
            .Include(a => a.Owner)
            .ToListAsync(cancellationToken);

        return Page();
    }
}
