using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

/// <summary>
/// The public page for one uploaded asset. The bytes are still served by
/// <c>/assets/{hash}</c>, which is what the game fetches; this page is the human-readable half.
/// </summary>
public sealed class AssetDetailModel(
    ArchiveDbContext db,
    ArchiveOptions options,
    StageSoundtracks soundtracks,
    AssetThumbnails thumbnails
)
    : ArchivePageModel(db)
{
    public Asset? Asset { get; private set; }

    /// <summary>
    /// The browser build's view of this upload, or null when it has no 3D view. The layout frames
    /// it; the page itself only describes the asset.
    /// </summary>
    public AssetPreview.PreviewRequest? Preview { get; private set; }

    /// <summary>True for the uploader and for an administrator; the page shows the edit link then.</summary>
    public bool CanEdit { get; private set; }
    public bool CanEditThumbnail => Asset is { } asset && StageThumbnailModel.CanEdit(options, Account, asset);
    public bool HasSoundtrack { get; private set; }
    public string? ShareThumbnailPath { get; private set; }
    public string ShareDescription { get; private set; } = "";

    /// <summary>Other public uploads by the same creator, newest first.</summary>
    public IReadOnlyList<(int Id, string Name, string Type)> More { get; private set; } = [];

    /// <summary>Published lists this asset belongs to, so its context is visible from the page.</summary>
    public IReadOnlyList<(string PublicId, string Name)> Lists { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await ResolveAccountAsync();

        Asset = await Db.Assets.Listed()
            .Include(a => a.Owner)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (Asset is null)

            return NotFound();

        CanEdit = Account is not null && (Asset.OwnerId == Account.Id || Account.IsModerator);
        Preview = AssetPreview.Request(options, Asset.Type, Asset.ContentHash);
        HasSoundtrack = Asset.Type == AssetType.Stage
                        && await soundtracks.HasPreviewAsync(Asset, HttpContext.RequestAborted);

        ShareThumbnailPath = thumbnails.Url(Asset);
        ShareDescription = DescribeForSharing(Asset);
        ViewData["Title"] = Asset.Name;
        ViewData["Preview"] = Preview;

        if (Asset.Owner is { IsDeleted: false } owner)
        {
            // Newest first by id: SQLite cannot ORDER BY a DateTimeOffset, and ids follow creation order.
            var rows = await Db.Assets.Listed()
                .Where(a => a.OwnerId == owner.Id && a.Id != Asset.Id)
                .OrderByDescending(a => a.Id)
                .Take(6)
                .Select(a => new { a.Id, a.Name, a.Type })
                .ToListAsync();

            More = rows.Select(a => (a.Id, a.Name, a.Type.ToString())).ToList();
        }

        // Only published lists: a draft list is an admin working document, not public context.
        var lists = await Db.AssetListEntries.AsNoTracking()
            .Where(entry => entry.AssetId == Asset.Id && entry.List.IsPublic)
            .OrderBy(entry => entry.List.Name)
            .Select(entry => new { entry.List.PublicId, entry.List.Name })
            .ToListAsync(HttpContext.RequestAborted);

        Lists = lists.Select(list => (list.PublicId, list.Name)).ToArray();

        return Page();
    }

    private static string DescribeForSharing(Asset asset)
    {
        var type = asset.Type == AssetType.StagePiece ? "Stage piece" : asset.Type.ToString();
        var byline = asset.Owner is { IsDeleted: false } owner ? $"{type} by {owner.Username}" : type;
        var description = string.Join(' ', (asset.Description ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (description.Length == 0)

            return $"{byline} on the NFM World Archive.";

        var text = new StringInfo(description);
        if (text.LengthInTextElements > 200)
            description = text.SubstringByTextElements(0, 200).TrimEnd() + "…";

        return $"{byline} · {description}";
    }

    public static string FormatSize(long bytes)
        => bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
            _ => $"{bytes / (1024.0 * 1024.0):0.#} MB"
        };
}
