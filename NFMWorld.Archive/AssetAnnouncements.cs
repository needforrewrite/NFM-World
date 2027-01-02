using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive;

/// <summary>
/// Posts one Discord webhook message the first time an upload becomes publicly listed.
/// Announcements are optional, and a failed post never fails the action that listed the asset:
/// the row stays eligible for a retry.
/// </summary>
public sealed class AssetAnnouncements(
    ArchiveDbContext db,
    ArchiveOptions options,
    AssetThumbnails thumbnails,
    IHttpClientFactory clients,
    ILogger<AssetAnnouncements> logger
)
{
    public const string HttpClientName = "archive-discord";

    private const int DescriptionLimit = 300;
    private const int BrandColor = 0x5865F2;

    public Task AnnounceAsync(int assetId, CancellationToken ct)
        => AnnounceAsync(assetId, fromThumbnailWorker: false, ct);

    internal Task AnnounceGeneratedThumbnailAsync(int assetId, CancellationToken ct)
        => AnnounceAsync(assetId, fromThumbnailWorker: true, ct);

    private async Task AnnounceAsync(int assetId, bool fromThumbnailWorker, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DiscordWebhookUrl))
            return;

        try
        {
            // Re-read rather than trusting the caller's instance: a staff replacement updates the
            // row with ExecuteUpdate, so a tracked entity can still carry the previous hash.
            var asset = await db.Assets
                .AsNoTracking()
                .Include(row => row.Owner)
                .FirstOrDefaultAsync(row => row.Id == assetId, ct);

            if (asset is null || asset.AnnouncedAt is not null || !asset.IsListed)
                return;

            // The thumbnail worker owns announcements for models to avoid racing the listing request.
            var usesThumbnailWorker = options.ThumbnailGenerationEnabled && AssetPreview.Mode(asset.Type) == "model";

            if (usesThumbnailWorker != fromThumbnailWorker || WaitingForCustomThumbnail(asset))
                return;

            var thumbnail = thumbnails.Url(asset);

            if (fromThumbnailWorker && thumbnail is null)
                return;

            var site = SiteUrl();
            var published = DateTimeOffset.UtcNow;
            var embed = new Dictionary<string, object?>
            {
                ["title"] = asset.Name,
                ["url"] = $"{site}/asset/{asset.Id}",
                ["color"] = BrandColor,
                ["fields"] = new object[]
                {
                    new { name = "Type", value = KindLabel(asset.Type), inline = true },
                    new
                    {
                        name = "Uploaded by", value = asset.Owner is { IsDeleted: false } owner ? owner.Username : "unknown",
                            inline = true
                    }
                },
                ["image"] = new { url = site + (thumbnail ?? "/branding/share-icon.png") },
                ["footer"] = new { text = "NFM World Archive" },
                ["timestamp"] = published.ToString("O")
            };

            if (Snippet(asset.Description) is { } description)
                embed["description"] = description;

            var payload = new
            {
                username = "NFM World Archive",
                // Upload names and descriptions are user input; never let them ping the channel.
                allowed_mentions = new { parse = Array.Empty<string>() },
                embeds = new[] { embed }
            };

            using var client = clients.CreateClient(HttpClientName);
            using var response = await client.PostAsync(
                options.DiscordWebhookUrl,
                JsonContent.Create(payload),
                ct
            );

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Discord refused the announcement for asset {AssetId} with status {StatusCode}",
                    asset.Id,
                    (int)response.StatusCode
                );

                return;
            }

            // Marked only after the post, so an outage leaves it eligible for a later retry. The
            // write itself is not cancelled with the request: the message is already out.
            await db.Assets
                .Where(row => row.Id == asset.Id && row.AnnouncedAt == null)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(row => row.AnnouncedAt, published),
                    CancellationToken.None
                );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The Discord announcement for asset {AssetId} could not be posted", assetId);
        }
    }

    private bool WaitingForCustomThumbnail(Asset asset)
        => asset.Type == AssetType.Stage
           && !thumbnails.HasCustomStage(asset)
           // Without the preview host the stage page cannot capture an image, so waiting would
           // mean never announcing.
           && AssetPreview.FrameOrigin(options) is not null;

    private string SiteUrl()
    {
        var configured = string.IsNullOrWhiteSpace(options.PublicSiteUrl)
            ? options.PublicBaseUrl
            : options.PublicSiteUrl;

        return configured.TrimEnd('/');
    }

    private static string? Snippet(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
            return null;

        var text = description.ReplaceLineEndings(" ").Trim();

        return text.Length <= DescriptionLimit ? text : text[..(DescriptionLimit - 1)] + "…";
    }

    private static string KindLabel(AssetType type) => type switch
    {
        AssetType.StagePiece => "Stage piece",
        AssetType.Ai => "AI",
        _ => AssetKinds.Name((byte)type)
    };
}
