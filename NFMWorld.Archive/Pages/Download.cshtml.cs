using Microsoft.AspNetCore.Mvc;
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
    public string WebUrl => Uri.TryCreate(AssetPreview.PreviewRoot(options), UriKind.Absolute, out var preview)
        ? preview.GetLeftPart(UriPartial.Authority) + "/"
        : "https://play.nfmw.net/";

    /// <summary>
    /// The wide hero: the full browser build in its menu-attract mode (<c>?attract=1</c>), which
    /// never advances past the attract shots. Framed inert (see <c>.download-hero iframe</c>).
    /// Null when no preview host is configured — the CSP <c>frame-src</c> only admits that origin
    /// then, same gate as the asset previews.
    /// </summary>
    public string? HeroUrl => Uri.TryCreate(AssetPreview.PreviewRoot(options), UriKind.Absolute, out var preview)
        ? preview.GetLeftPart(UriPartial.Authority) + "/?attract=1"
        : null;

    public async Task<IActionResult> OnGetAsync()
    {
        await ResolveAccountAsync();

        return Page();
    }
}
