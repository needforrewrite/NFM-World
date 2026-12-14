using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive;

/// <summary>
/// Posts one Discord webhook message the first time an upload becomes publicly listed.
/// Announcements are optional, and a failed post never fails the action that listed the asset:
/// the row stays unannounced and the next change to it retries.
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

    public async Task AnnounceAsync(int assetId, CancellationToken ct)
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

            // Only a stage has a custom thumbnail, and the embed's image is fixed once the message
            // is posted. Wait for that image; saving one on the stage's asset page calls back
            // here. Other kinds post at listing with whatever thumbnail the worker has. The editor
            // is a web page, so in practice the save happens after the upload is listed.
            if (WaitingForCustomThumbnail(asset))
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
                    new { name = "Uploaded by", value = asset.Owner?.Username ?? "unknown", inline = true }
                },
                ["image"] = new { url = ImageUrl(asset) },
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

    // The same image the asset page serves as its OpenGraph image, sent as the embed's large
    // image rather than its small thumbnail.
    private string ImageUrl(Asset asset)
    {
        var site = SiteUrl();
        var thumbnail = thumbnails.Url(asset);

        return thumbnail is null ? $"{site}/branding/share-icon.png" : site + thumbnail;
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
