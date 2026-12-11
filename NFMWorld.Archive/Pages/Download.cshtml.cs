using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

/// <summary>The public landing page for getting the game: desktop stable, dev builds, and the web build.</summary>
public sealed class DownloadModel(ArchiveDbContext db, ArchiveOptions options) : ArchivePageModel(db)
{
    /// <summary>Latest stable release; GitHub redirects this to the newest non-prerelease tag.</summary>
    public string StableUrl => "https://github.com/needforrewrite/NFM-World/releases/latest";

    /// <summary>Every release, newest first; branch builds land here as prereleases.</summary>
    public string DevBuildsUrl => "https://github.com/needforrewrite/NFM-World/releases";

    /// <summary>
    /// The full browser build. The preview head is deployed under the same origin
    /// (<c>Archive:GamePreviewUrl</c>), with the game itself at its root.
    /// </summary>
    public string WebUrl => Uri.TryCreate(options.GamePreviewUrl, UriKind.Absolute, out var preview)
        ? preview.GetLeftPart(UriPartial.Authority) + "/"
        : "https://play.nfmw.net/";

    /// <summary>The wide preview above the cards, framed from the preview head; null when unconfigured.</summary>
    public string? HeroPreviewUrl { get; private set; }

    public string? HeroStageName { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        await ResolveAccountAsync();

        // The first shipped stage, in the preview head the asset pages already frame.
        var hero = await Db.StockAssets.AsNoTracking()
            .SelectableStock()
            .Where(asset => asset.Type == AssetType.Stage)
            .OrderBy(asset => asset.GameId)
            .FirstOrDefaultAsync(HttpContext.RequestAborted);

        if (hero is not null)
        {
            HeroPreviewUrl = AssetPreview.Url(options, AssetType.Stage, hero.ContentHash);
            HeroStageName = hero.Name;
        }

        return Page();
    }
}
