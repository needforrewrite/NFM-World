using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

public sealed class ThumbnailWorker(
    ArchiveOptions options,
    AssetThumbnails thumbnails,
    ThumbnailQueue jobs,
    IServiceScopeFactory scopes,
    ILogger<ThumbnailWorker> logger
) : BackgroundService
{
    private static readonly TimeSpan BackfillInterval = TimeSpan.FromMinutes(1);
    private DateTimeOffset _nextStageUpgrade;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.ThumbnailGenerationEnabled && string.IsNullOrWhiteSpace(options.DiscordWebhookUrl))
            return;

        var nextBackfill = DateTimeOffset.MinValue;

        while (!stoppingToken.IsCancellationRequested)
        {
            var backfill = DateTimeOffset.UtcNow >= nextBackfill;

            try
            {
                if (options.ThumbnailGenerationEnabled)
                    await ProcessAsync(backfill, stoppingToken);
                else if (backfill)
                    await RetryAnnouncementsAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Archive thumbnail generation will retry on the next pass");
            }

            if (backfill)
                nextBackfill = DateTimeOffset.UtcNow + BackfillInterval;
            var wait = nextBackfill - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                await jobs.WaitAsync(wait, stoppingToken);
        }
    }

    private async Task ProcessAsync(bool backfill, CancellationToken ct)
    {
        ThumbnailBrowser? browser = null;
        var retry = new List<(Asset Asset, AssetPreview.PreviewRequest Preview)>();
        var captured = false;
        var after = int.MaxValue;

        try
        {
            await ProcessQueuedAsync();

            if (backfill)
                await RetryAnnouncementsAsync(ct);

            while (backfill)
            {
                var batch = await ReadBatchAsync(after, ct);

                if (batch.Count == 0)
                    break;
                after = batch[^1].Id;

                foreach (var asset in batch)
                {
                    await ProcessQueuedAsync();
                    await ProcessAssetAsync(asset);
                }
            }

            foreach (var (asset, preview) in retry)
            {
                await ProcessQueuedAsync();
                if (!captured || !await CaptureAsync(browser!, asset, preview, ct))
                    logger.LogInformation("The preview could not capture a thumbnail for asset {AssetId}", asset.Id);
            }
        }
        finally
        {
            if (browser is not null)
                await browser.DisposeAsync();
        }

        async Task ProcessQueuedAsync()
        {
            while (jobs.TryRead(out var id))
            {
                var asset = await ReadQueuedAsync(id, ct);
                if (asset is not null)
                    await ProcessAssetAsync(asset);
            }
        }

        async Task ProcessAssetAsync(Asset asset)
        {
            if (thumbnails.StoredRevision(asset) is { } revision
                && (asset.Type != AssetType.Stage
                    || revision >= AssetThumbnails.StageRevision
                    || DateTimeOffset.UtcNow < _nextStageUpgrade))
            {
                await AnnounceModelAsync(asset, ct);

                return;
            }

            var preview = AssetPreview.Request(options, asset.Type, asset.ContentHash);

            if (preview is null)
                return;

            browser ??= await ThumbnailBrowser.StartAsync(options, ct);
            if (await CaptureAsync(browser, asset, preview, ct))
                captured = true;
            else
                retry.Add((asset, preview));
        }
    }

    private async Task<Asset?> ReadQueuedAsync(int id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        return await db.Assets.Listed().AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, ct);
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
        await AnnounceModelAsync(asset, ct);
        if (asset.Type == AssetType.Stage && stageRevision < AssetThumbnails.StageRevision)
            _nextStageUpgrade = DateTimeOffset.UtcNow.AddMinutes(10);

        return true;
    }

    private async Task AnnounceModelAsync(Asset asset, CancellationToken ct)
    {
        if (asset.AnnouncedAt is not null || string.IsNullOrWhiteSpace(options.DiscordWebhookUrl))
            return;

        using var scope = scopes.CreateScope();
        var announcements = scope.ServiceProvider.GetRequiredService<AssetAnnouncements>();

        if (AssetPreview.Mode(asset.Type) == "model")
            await announcements.AnnounceGeneratedThumbnailAsync(asset.Id, ct);
        else
            await announcements.AnnounceAsync(asset.Id, ct);
    }

    private async Task RetryAnnouncementsAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DiscordWebhookUrl))
            return;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
        var announcements = scope.ServiceProvider.GetRequiredService<AssetAnnouncements>();
        var ids = await db.Assets.Listed().AsNoTracking()
            .Where(asset => asset.AnnouncedAt == null)
            .OrderByDescending(asset => asset.Id)
            .Take(100)
            .Select(asset => asset.Id)
            .ToListAsync(ct);

        foreach (var id in ids)
        {
            var asset = await db.Assets.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, ct);

            if (asset is null)
                continue;

            if (options.ThumbnailGenerationEnabled && AssetPreview.Mode(asset.Type) == "model")
                await announcements.AnnounceGeneratedThumbnailAsync(id, ct);
            else
                await announcements.AnnounceAsync(id, ct);
        }
    }

    private async Task<List<Asset>> ReadBatchAsync(int after, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();

        return await db.Assets.Listed().AsNoTracking()
            .Where(a => a.Id < after
                        && (a.Type == AssetType.Car
                            || a.Type == AssetType.Stage
                            || a.Type == AssetType.StagePiece
                            || a.Type == AssetType.Wheel
                            || a.Type == AssetType.Skin)
            )
            .OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
    }
}
