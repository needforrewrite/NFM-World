using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

/// <summary>
/// The link from an upload to the browser build's standalone preview page. Both pages that list
/// uploads build theirs here, so the query string lives in one place.
/// </summary>
/// <remarks>
/// The preview runs on its own origin, so the page also names the archive to download from: the
/// game fetches <c>{PublicBaseUrl}/assets/{hash}</c> cross-origin, which is what
/// <see cref="CorsOrigins"/> admits.
/// </remarks>
public static class AssetPreview
{
    /// <summary>
    /// One upload as the shell needs it: the frame URL for a cold load, and the parts the running
    /// frame is told to switch to when the page navigates without reloading.
    /// </summary>
    public sealed record PreviewRequest(string Url, string Hash, string Mode, string ArchiveUrl, string Replay = "");

    /// <summary>The <c>preview=</c> value for a stored kind, or null when it has no 3D view.</summary>
    public static string? Mode(AssetType type) => type switch
    {
        AssetType.Stage => "stage",
        AssetType.Car or AssetType.StagePiece or AssetType.Wheel or AssetType.Skin => "model",
        _ => null
    };

    /// <summary>The preview for an upload, or null when it cannot be previewed.</summary>
    public static PreviewRequest? Request(ArchiveOptions options, AssetType type, string contentHash)
        => Request(options, Mode(type), contentHash);

    internal static string? ReviewUrl(ArchiveOptions options, AssetType type, string contentHash)
        => Request(options, type == AssetType.Texture ? "texture" : Mode(type), contentHash)?.Url;

    private static PreviewRequest? Request(ArchiveOptions options, string? mode, string contentHash)
    {
        if (mode is null || PreviewRoot(options) is not { } root)
            return null;

        var archive = options.PublicBaseUrl;

        return new PreviewRequest(
            $"{root}/index.html?hash={Uri.EscapeDataString(contentHash)}"
            + $"&preview={mode}&archive={Uri.EscapeDataString(archive)}",
            contentHash,
            mode,
            archive
        );
    }

    /// <summary>Where an upload opens in the browser build, or null when it cannot be previewed.</summary>
    public static string? Url(ArchiveOptions options, AssetType type, string contentHash)
        => Request(options, type, contentHash)?.Url;

    /// <summary>
    /// The frame that shows a car wearing an item, without the car and item: the item form's script
    /// adds those (<c>hash</c> and <c>item</c>) and keeps them current.
    /// </summary>
    public static string? CosmeticFrame(ArchiveOptions options)
        => PreviewRoot(options) is { } root
            ? $"{root}/index.html?preview=cosmetic"
              + $"&archive={Uri.EscapeDataString(options.PublicBaseUrl)}"
            : null;

    public static bool CanPreviewTimeTrials(ArchiveOptions options) => PreviewRoot(options) is not null;

    public static PreviewRequest? TimeTrialRequest(ArchiveOptions options, int replayId)
    {
        if (replayId <= 0 || PreviewRoot(options) is not { } root)
            return null;

        var archive = options.PublicBaseUrl;

        return new PreviewRequest(
            $"{root}/index.html?preview=timetrial&replay={replayId}"
            + $"&archive={Uri.EscapeDataString(archive)}",
            "",
            "timetrial",
            archive,
            replayId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
    }

    /// <summary>
    /// The scheme and host the preview is served from, for the page's <c>frame-src</c>. Null when no
    /// preview host is configured, in which case nothing is framed either.
    /// </summary>
    public static string? FrameOrigin(ArchiveOptions options)
    {
        if (PreviewRoot(options) is not { } root
            || !Uri.TryCreate(root, UriKind.Absolute, out var uri))
            return null;

        return $"{uri.Scheme}://{uri.Authority}";
    }

    internal static string? PreviewRoot(ArchiveOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.GamePreviewUrl))
            return null;

        // A bare "game.example" would otherwise be parsed as a path and read as a same-origin frame.
        var url = options.GamePreviewUrl.Trim();
        if (!url.Contains("://", StringComparison.Ordinal))
            url = "https://" + url;

        return Uri.TryCreate(url, UriKind.Absolute, out _) ? url.TrimEnd('/') : null;
    }
}
