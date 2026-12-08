using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive.Data;

public sealed class RaceAssetLeaseSweeper(IServiceScopeFactory scopes, ILogger<RaceAssetLeaseSweeper> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await SweepAsync(
                    scope.ServiceProvider.GetRequiredService<ArchiveDbContext>(),
                    scope.ServiceProvider.GetRequiredService<FileStorage>(),
                    DateTimeOffset.UtcNow,
                    stoppingToken
                );
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Could not clean up expired race asset leases");
            }
        }
    }

    public static async Task SweepAsync(ArchiveDbContext db, FileStorage storage, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.ToUnixTimeMilliseconds();
        var expired = db.RaceAssetLeases.Where(lease => lease.ExpiresAtUnixMs <= cutoff);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var paths = await expired.Select(lease => lease.StoragePath).Distinct().ToListAsync(ct);

        if (paths.Count > 0)
        {
            await expired.ExecuteDeleteAsync(ct);
            foreach (var path in paths)
                await storage.DeleteIfUnreferencedAsync(path, db, ct);
        }

        await transaction.CommitAsync(ct);
    }
}
