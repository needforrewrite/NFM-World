using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Navigation;

namespace NFMWorld.Archive;

/// <summary>
/// Bakes the bot navigation of published stages, at startup and when one is published, so players do
/// not simulate it at load.
/// It is stored beside the uploads instead of inside them, because a stage's address is the hash of
/// its bytes. A new navigation or physics version or changed stock models make every file outdated, and the next start redoes them.
/// </summary>
public sealed class StageNavigationBaker(
    ArchiveOptions options,
    FileStorage storage,
    ValidatorRunner validator,
    StageNavigationQueue queue,
    IServiceScopeFactory scopes,
    ILogger<StageNavigationBaker> logger
) : BackgroundService
{
    private readonly string _folder = Path.Combine(storage.Root, "navigation");
    private readonly int _workers = File.Exists(options.ValidatorPath)
        ? options.NavigationWorkers ?? Math.Max(1, Environment.ProcessorCount / 2)
        : 0;

    private readonly Lazy<string> _models = new(
        () => StockNavigation.HashModels(options.ValidatorWorkingDirectory ?? Path.GetDirectoryName(options.ValidatorPath)!)
    );

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_workers <= 0)
            return Task.CompletedTask;

        // Left behind by a server that stopped while baking.
        if (Directory.Exists(_folder))
            foreach (var file in Directory.EnumerateFiles(_folder, "*.tmp"))
                File.Delete(file);

        // Side by side, so a new upload does not wait for the startup pass.
        return Task.WhenAll(BakeExistingAsync(stoppingToken), BakePublishedAsync(stoppingToken));
    }

    private async Task BakePublishedAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var stage = await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>().Assets.Servable().AsNoTracking()
                    .Where(asset => asset.Id == id && asset.Type == AssetType.Stage && asset.IsValidated)
                    .Select(asset => new { asset.ContentHash, asset.StoragePath })
                    .FirstOrDefaultAsync(stoppingToken);

                if (stage is not null
                    && IsStale(stage.ContentHash)
                    && await BakeAsync(stage.ContentHash, stage.StoragePath, stoppingToken))
                    logger.LogInformation("Baked navigation for new stage {Hash}", stage.ContentHash);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Could not bake navigation for asset {Id}; it is retried at the next start", id);
            }
        }
    }

    private async Task BakeExistingAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Baking stage navigation stopped; it continues at the next start");
        }
    }

    /// <summary>Bakes every missing or outdated file and returns how many stages now have a new one.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (_workers <= 0)
            return 0;

        Directory.CreateDirectory(_folder);
        // Listed before the stages, so the file of a stage published in between is not taken for an orphan.
        var files = Directory.GetFiles(_folder, "*" + StockNavigation.Extension);
        // Most downloaded first.
        (string Hash, string Path)[] stages;

        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            stages = (await db.Assets.AsNoTracking()
                .Where(asset => asset.Type == AssetType.Stage && asset.IsValidated && !asset.IsTakedown)
                .OrderByDescending(asset => asset.DownloadCount)
                .Select(asset => new { asset.ContentHash, asset.StoragePath })
                .ToListAsync(ct))
                .DistinctBy(stage => stage.ContentHash)
                .Select(stage => (stage.ContentHash, stage.StoragePath))
                .ToArray();
        }

        var hashes = stages.Select(stage => stage.Hash).ToHashSet();
        // Stages deleted since the last start.
        foreach (var file in files)
            if (!hashes.Contains(Path.GetFileNameWithoutExtension(file)))
                File.Delete(file);

        var stale = stages.Where(stage => IsStale(stage.Hash)).ToArray();

        if (stale.Length == 0)
            return 0;

        logger.LogInformation("Baking navigation for {Count} stages, {Workers} at a time", stale.Length, _workers);
        var clock = Stopwatch.StartNew();
        var baked = 0;
        await Parallel.ForEachAsync(
            stale,
            new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = ct },
            async (stage, token) =>
            {
                if (await BakeAsync(stage.Hash, stage.Path, token))
                    Interlocked.Increment(ref baked);
            }
        );
        logger.LogInformation(
            "Baked navigation for {Baked} of {Count} stages in {Seconds:F0} s",
            baked,
            stale.Length,
            clock.Elapsed.TotalSeconds
        );

        return baked;
    }

    /// <summary>A stage's baked navigation, or null when there is none a client of this version can use.</summary>
    public async Task<byte[]?> ReadAsync(string hash, string version, CancellationToken ct)
    {
        if (version != StockNavigation.Version || !File.Exists(PathFor(hash)))
            return null;

        try
        {
            var file = await File.ReadAllBytesAsync(PathFor(hash), ct);

            return StockNavigation.IsUsable(file, hash) ? file : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private bool IsStale(string hash)
        => !File.Exists(PathFor(hash)) || !StockNavigation.IsCurrent(File.ReadAllBytes(PathFor(hash)), hash, _models.Value);

    private async Task<bool> BakeAsync(string hash, string storagePath, CancellationToken ct)
    {
        // Deleted since the pass started.
        if (!storage.Exists(storagePath))
            return false;

        Directory.CreateDirectory(_folder);
        var temporary = Path.Combine(_folder, $"{hash}.{Guid.NewGuid():N}.tmp");

        try
        {
            var result = await validator.RunBackgroundAsync(
                "navigation",
                [Path.Combine(storage.Root, storagePath), temporary, hash, _models.Value],
                options.NavigationTimeout,
                ct
            );
            ct.ThrowIfCancellationRequested();

            if (!result.Ok)
            {
                logger.LogWarning("Could not bake navigation for {Hash}: {Error}", hash, result.Error);

                // A refused stage would be refused again. A crash, a stage deleted meanwhile, or a time
                // limit reached on a busy host is not the stage's fault, so the next start retries it.
                if (!storage.Exists(storagePath) || result.Output is null)
                    return false;
                await File.WriteAllBytesAsync(temporary, StockNavigation.Unbakeable(hash, _models.Value), ct);
            }

            File.Move(temporary, PathFor(hash), overwrite: true);

            return result.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not store navigation for {Hash}; it is retried at the next start", hash);

            return false;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string PathFor(string hash) => Path.Combine(_folder, hash + StockNavigation.Extension);
}
