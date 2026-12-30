using System.Net.Http.Json;
using NFMWorld.Archive.Pages;

namespace NFMWorld.Archive;

/// <summary>One recorded time trial to announce. <see cref="PreviousTicks"/> is the driver's previous
/// ranked time on the same board when this upload replaced it, otherwise null.
/// <see cref="DisplacedUsername"/> is the driver who held the new position before this upload.</summary>
public sealed record TimeTrialAnnouncement(
    string Username,
    string StageName,
    string CarName,
    string StageKey,
    string CarKey,
    int TotalTicks,
    int? PreviousTicks,
    bool IsBoardRecord,
    int Position,
    int TotalEntries,
    string? DisplacedUsername
);

/// <summary>
/// Posts one Discord webhook message when a new time trial is recorded. Announcements are
/// optional, and a failed post never fails the upload: the caller has already saved the row.
/// </summary>
public sealed class TimeTrialAnnouncements(
    ArchiveOptions options,
    IHttpClientFactory clients,
    ILogger<TimeTrialAnnouncements> logger
)
{
    private const int BrandColor = 0x5865F2;

    public async Task AnnounceAsync(TimeTrialAnnouncement announcement, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DiscordTimeTrialWebhookUrl))
            return;

        try
        {
            var fields = new List<object>
            {
                new { name = "Driver", value = Truncate(announcement.Username, 256), inline = true },
                new { name = "Car", value = Truncate(announcement.CarName, 256), inline = true },
                new { name = "Time", value = LeaderboardsModel.FormatTime(announcement.TotalTicks), inline = true },
                new { name = "Position", value = $"#{announcement.Position} of {announcement.TotalEntries}", inline = true }
            };

            if (announcement.DisplacedUsername is { } displaced)
                fields.Add(new { name = "Displaced", value = Truncate(displaced, 256), inline = true });

            if (announcement.PreviousTicks is { } previous && previous > announcement.TotalTicks)
                fields.Add(
                    new
                    {
                        name = "Improved by",
                        value = LeaderboardsModel.FormatTime(previous - announcement.TotalTicks),
                        inline = true
                    }
                );

            var title = announcement.IsBoardRecord
                ? $"New board record on {announcement.StageName}"
                : $"New time trial on {announcement.StageName}";

            var embed = new Dictionary<string, object?>
            {
                ["title"] = Truncate(title, 256),
                ["url"] = $"{SiteUrl()}/leaderboards?stageKey={announcement.StageKey}&carKey={announcement.CarKey}",
                ["color"] = BrandColor,
                ["fields"] = fields,
                ["footer"] = new { text = "NFM World Archive" },
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("O")
            };

            var payload = new
            {
                username = "NFM World Archive",
                // Usernames and stage/car names are user input; never let them ping the channel.
                allowed_mentions = new { parse = Array.Empty<string>() },
                embeds = new[] { embed }
            };

            using var client = clients.CreateClient(AssetAnnouncements.HttpClientName);
            using var response = await client.PostAsync(options.DiscordTimeTrialWebhookUrl, JsonContent.Create(payload), ct);

            if (!response.IsSuccessStatusCode)
                logger.LogWarning(
                    "Discord refused the time-trial announcement for {Stage} with status {StatusCode}",
                    announcement.StageName,
                    (int)response.StatusCode
                );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The Discord time-trial announcement could not be posted");
        }
    }

    // Same fallback as AssetAnnouncements.SiteUrl.
    private string SiteUrl()
    {
        var configured = string.IsNullOrWhiteSpace(options.PublicSiteUrl)
            ? options.PublicBaseUrl
            : options.PublicSiteUrl;

        return configured.TrimEnd('/');
    }

    private static string Truncate(string value, int limit)
        => value.Length <= limit ? value : value[..(limit - 1)] + "…";
}
