using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

public sealed class ThumbnailWorker(
    ArchiveOptions options,
    AssetThumbnails thumbnails,
    IServiceScopeFactory scopes,
    ILogger<ThumbnailWorker> logger
) : BackgroundService
{
    private DateTimeOffset _nextStageUpgrade;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(options.GamePreviewUrl)
            || string.IsNullOrWhiteSpace(options.ThumbnailBrowserPath) && string.IsNullOrWhiteSpace(
                options.ThumbnailBrowserEndpoint
            ))

            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await BackfillAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Archive thumbnail generation will retry on the next pass");
            }

            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }

    private async Task BackfillAsync(CancellationToken ct)
    {
        ThumbnailBrowser? browser = null;
        var retry = new List<(Asset Asset, AssetPreview.PreviewRequest Preview)>();
        var captured = false;
        var after = int.MaxValue;

        try
        {
            while (true)
            {
                var batch = await ReadBatchAsync(after, ct);

                if (batch.Count == 0)

                    break;
                after = batch[^1].Id;

                foreach (var asset in batch)
                {
                    if (thumbnails.StoredRevision(asset) is { } revision
                        && (asset.Type != AssetType.Stage || revision == AssetThumbnails.StageRevision
                            || DateTimeOffset.UtcNow < _nextStageUpgrade))

                        continue;

                    var preview = AssetPreview.Request(options, asset.Type, asset.ContentHash);

                    if (preview is null)

                        continue;

                    browser ??= await ThumbnailBrowser.StartAsync(options, ct);
                    if (await CaptureAsync(browser, asset, preview, ct))
                        captured = true;
                    else
                        retry.Add((asset, preview));
                }
            }

            foreach (var (asset, preview) in retry)
            {
                if (!captured || !await CaptureAsync(browser!, asset, preview, ct))
                    logger.LogInformation("The preview could not capture a thumbnail for asset {AssetId}", asset.Id);
            }
        }
        finally
        {
            if (browser is not null)
                await browser.DisposeAsync();
        }
    }

    private async Task<bool> CaptureAsync(
        ThumbnailBrowser browser,
        Asset asset,
        AssetPreview.PreviewRequest preview,
        CancellationToken ct
    )
    {
        var (image, stageRevision) = await browser.RenderAsync(preview, ct);

        if (image is null)

            return false;

        await thumbnails.SaveAsync(asset, image, stageRevision, ct);
        if (asset.Type == AssetType.Stage && stageRevision < AssetThumbnails.StageRevision)
            _nextStageUpgrade = DateTimeOffset.UtcNow.AddMinutes(10);

        return true;
    }

    private async Task<List<Asset>> ReadBatchAsync(int after, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        return await db.Assets.Listed().AsNoTracking()
            .Where(a => a.Id < after
                        && (a.Type == AssetType.Car || a.Type == AssetType.Stage
                            || a.Type == AssetType.StagePiece || a.Type == AssetType.Wheel)
            )
            .OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
    }
}
