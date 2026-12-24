using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Cache;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

/// <summary>Seals the uploads stored before <see cref="ArchiveOptions.EncryptAssets"/> was turned on.</summary>
public sealed class AssetEncryptionMigration(
    IServiceScopeFactory scopes,
    FileStorage storage,
    CloudflareCache edge,
    ILogger<AssetEncryptionMigration> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await RunAsync(scope.ServiceProvider.GetRequiredService<ArchiveDbContext>(), stoppingToken);
    }

    public async Task<int> RunAsync(ArchiveDbContext db, CancellationToken ct)
    {
        var files = await db.Assets.Select(asset => new { asset.ContentHash, asset.StoragePath })
            .Concat(db.AssetPendingVersions.Select(version => new { version.ContentHash, version.StoragePath }))
            .ToListAsync(ct);
        List<string> sealedHashes = [];

        foreach (var file in files.DistinctBy(file => file.StoragePath))
        {
            try
            {
                if (await IsPlainRadpackAsync(file.StoragePath, ct) && await storage.SealAssetAsync(file.StoragePath, ct))
                    sealedHashes.Add(file.ContentHash);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Could not encrypt {Hash}; it is retried at the next start", file.ContentHash);
            }
        }

        if (sealedHashes.Count > 0)
        {
            logger.LogInformation("Encrypted {Count} stored assets", sealedHashes.Count);
            // The edge holds the plain bytes for a year otherwise.
            await edge.PurgeAssetsAsync(sealedHashes);
        }

        return sealedHashes.Count;
    }

    private async Task<bool> IsPlainRadpackAsync(string relativePath, CancellationToken ct)
    {
        await using var stream = storage.OpenRead(relativePath);

        if (stream is null)
            return false;

        var head = new byte[3];

        return await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct) == head.Length
               && head.AsSpan().SequenceEqual("RAD"u8);
    }
}
