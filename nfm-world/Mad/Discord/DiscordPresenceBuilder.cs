using NFMWorld.Gameplay;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Discord;

internal static class DiscordPresenceBuilder
{
    private const string Site = "https://nfmw.net";
    private const string LogoUrl = Site + "/branding/share-icon.png";

    private static readonly DiscordPresenceButton DiscordButton = new("Join the Discord", "https://discord.gg/dWYbcCg2r8");
    private static readonly DiscordPresenceButton DownloadButton = new("Download NFM World", Site + "/download");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static readonly DiscordThumbnails Thumbnails = new(async url =>
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);

            return response.IsSuccessStatusCode;
        }
    );

    public static DiscordPresence Simple(string key, string details, string? state = null)
        => new(
            details,
            state,
            LargeImage: LogoUrl,
            LargeImageText: "NFM World",
            Button1: DiscordButton,
            Button2: DownloadButton,
            ActivityKey: key
        );

    /// <summary>A presence with the stage's picture, or the logo when it has no public one.</summary>
    public static DiscordPresence Stage(string key, string details, string? state, string? stageId, string? stageName)
        => Thumbnails.Verified(ThumbnailUrl(stageId)) is { } thumbnail
            ? Simple(key, details, state) with
            {
                LargeImage = thumbnail,
                LargeImageText = stageName,
                SmallImage = LogoUrl,
                SmallImageText = "NFM World"
            }
            : Simple(key, details, state);

    private static string? ThumbnailUrl(string? stageId)
    {
        if (MultiplayerContentPolicy.IsStockStage(stageId))
            return $"{Site}/stock-thumbnails/{stageId}.webp";

        // Discord fetches the picture itself, so an archive on this machine is no use to it.
        return RadpackReader.IsArchiveId(stageId ?? "")
               && ContentHashes.TryResolve(stageId, out var hash)
               && Uri.TryCreate(ArchiveEndpoint.Url, UriKind.Absolute, out var archive)
               && !archive.IsLoopback
            ? $"{ArchiveEndpoint.Url.TrimEnd('/')}/assets/{hash}/thumbnail.webp"
            : null;
    }

    public static string StageName(BaseStageRenderingPhase phase)
        => phase.CurrentStage?.Backend.Name is { } name && !string.IsNullOrWhiteSpace(name)
            ? name
            : DisplayName(phase.StageName);

    /// <summary>A readable name for a stage that has not loaded yet: <c>nfm1/4_grapefruit</c> is "grapefruit".</summary>
    public static string DisplayName(string? stageId)
    {
        if (string.IsNullOrWhiteSpace(stageId))
            return "Stage";

        if (RadpackReader.IsArchiveId(stageId))
            return "Archive stage";

        var name = stageId[(stageId.LastIndexOf('/') + 1)..].TrimStart("0123456789".ToCharArray()).Replace('_', ' ').Trim();

        return name.Length > 0 ? name : "Stage";
    }
}
