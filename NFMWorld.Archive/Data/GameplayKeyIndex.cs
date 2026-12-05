using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Content;

namespace NFMWorld.Archive.Data;

/// <summary>A server-owned asset a gameplay key resolves to.</summary>
public sealed record GameplayAsset(
    string Key,
    string ContentHash,
    string StoragePath,
    string Name,
    StockAsset? Stock,
    int? AssetId
);

/// <summary>
/// Content-addressed cache of gameplay keys (<see cref="GameplayKey"/>) for every available stage
/// and car, and the lookup that turns a replay's key into the asset the archive simulates it on.
/// The key is a pure function of the bytes, so rows are filled lazily and never go stale; assets
/// whose file cannot be keyed (legacy .rad, bad bytes) simply never match.
/// </summary>
public sealed class GameplayKeyIndex(FileStorage storage, ValidatorRunner validator, ILogger<GameplayKeyIndex> logger)
{
    private const int BatchSize = 100;
    public const int Version = NFMWorldLibrary.Content.GameplayIdentity.Version;

    /// <summary>
    /// The name of a board whose stage or car no longer has an available asset, dated by the last
    /// activity on that version so two retired versions can be told apart.
    /// </summary>
    public static string OldLabel(string name, DateTimeOffset newestActivity)
        => $"{name} (Old, {newestActivity.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)})";

    /// <summary>The newest <see cref="TimeTrial.CreatedAt"/> among the valid rows on each key.</summary>
    public static async Task<Dictionary<string, DateTimeOffset>> NewestActivityAsync(
        ArchiveDbContext db,
        AssetType kind,
        IReadOnlyCollection<string> keys,
        CancellationToken ct
    )
    {
        if (keys.Count == 0)
            return [];

        // SQLite cannot aggregate a DateTimeOffset, so the grouping is done here.
        var rows = kind == AssetType.Stage
            ? await db.TimeTrials.Where(t => t.IsValid && t.StageKey != null && keys.Contains(t.StageKey))
                .Select(t => new { Key = t.StageKey!, t.CreatedAt }).ToListAsync(ct)
            : await db.TimeTrials.Where(t => t.IsValid && t.CarKey != null && keys.Contains(t.CarKey))
                .Select(t => new { Key = t.CarKey!, t.CreatedAt }).ToListAsync(ct);

        return rows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Max(r => r.CreatedAt), StringComparer.Ordinal);
    }

    /// <summary>One filler at a time, so two uploads that miss together do not insert the same rows.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static bool IsKeyedKind(AssetType kind) => kind is AssetType.Stage or AssetType.Car;

    public static bool IsKey(string? value)
        => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static IQueryable<Asset> Available(ArchiveDbContext db, AssetType kind)
        => db.Assets.Listed().Where(a => a.IsValidated && a.Type == kind);

    private static IQueryable<StockAsset> AvailableStock(ArchiveDbContext db, AssetType kind)
        => db.StockAssets.Where(a => a.IsListed && a.Type == kind);

    /// <summary>Keys every available stage and car that lacks a row at the current version.</summary>
    public async Task EnsureAsync(ArchiveDbContext db, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);

        try
        {
            foreach (var kind in new[] { AssetType.Stage, AssetType.Car })
                await EnsureKindAsync(db, kind, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureKindAsync(ArchiveDbContext db, AssetType kind, CancellationToken ct)
    {
        var known = await db.GameplayKeys.Where(k => k.Kind == kind && k.IdentityVersion == Version)
            .Select(k => k.ContentHash).ToListAsync(ct);
        var done = known.ToHashSet(StringComparer.Ordinal);
        var candidates = (await Available(db, kind).Select(a => new { a.ContentHash, a.StoragePath }).ToListAsync(ct))
            .Concat(await AvailableStock(db, kind).Select(a => new { a.ContentHash, a.StoragePath }).ToListAsync(ct));
        var pending = candidates.Where(a => !done.Contains(a.ContentHash) && storage.Exists(a.StoragePath))
            .DistinctBy(a => a.ContentHash).ToList();

        foreach (var batch in pending.Chunk(BatchSize))
        {
            var byPath = batch.ToDictionary(a => Path.Combine(storage.Root, a.StoragePath), StringComparer.Ordinal);
            var result = await validator.RunAsync("gameplay-keys", [kind.ToString(), .. byPath.Keys], ct);

            // A failed run (not configured, timed out) caches nothing, so the next miss retries.
            if (!result.Ok || result.Output is not { } output || !output.TryGetProperty("keys", out var keys))
            {
                logger.LogWarning("Could not compute gameplay keys: {Error}", result.Error ?? "Missing keys");

                return;
            }

            foreach (var entry in keys.EnumerateArray())
            {
                var path = entry.GetProperty("path").GetString();
                var key = entry.TryGetProperty("key", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;

                if (path is null || !byPath.TryGetValue(path, out var asset))
                    continue;

                db.GameplayKeys.Add(
                    new GameplayKey
                    {
                        ContentHash = asset.ContentHash, Kind = kind, IdentityVersion = Version,
                        Key = IsKey(key) ? key : null
                    }
                );
            }

            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<GameplayAsset?> FindAsync(ArchiveDbContext db, AssetType kind, string key, CancellationToken ct)
        => (await ResolveAsync(db, kind, [key], ct)).GetValueOrDefault(key);

    /// <summary>
    /// The asset for each key that has one. Stock wins over uploads, then the lowest asset id, so
    /// the answer for a key does not change when a gameplay-identical upload arrives.
    /// </summary>
    public async Task<Dictionary<string, GameplayAsset>> ResolveAsync(
        ArchiveDbContext db,
        AssetType kind,
        IReadOnlyCollection<string> keys,
        CancellationToken ct
    )
    {
        var resolved = new Dictionary<string, GameplayAsset>(StringComparer.Ordinal);

        if (keys.Count == 0)
            return resolved;

        var rows = await db.GameplayKeys
            .Where(k => k.Kind == kind && k.IdentityVersion == Version && k.Key != null && keys.Contains(k.Key))
            .Select(k => new { k.ContentHash, Key = k.Key! }).ToListAsync(ct);
        var keyOf = rows.ToDictionary(r => r.ContentHash, r => r.Key, StringComparer.Ordinal);
        var hashes = keyOf.Keys.ToArray();

        foreach (var stock in await AvailableStock(db, kind).AsNoTracking().Where(a => hashes.Contains(a.ContentHash))
            .OrderBy(a => a.GameId).ToListAsync(ct))
            resolved.TryAdd(
                keyOf[stock.ContentHash],
                new GameplayAsset(keyOf[stock.ContentHash], stock.ContentHash, stock.StoragePath, stock.Name, stock, null)
            );

        foreach (var asset in await Available(db, kind).AsNoTracking().Where(a => hashes.Contains(a.ContentHash))
            .OrderBy(a => a.Id).ToListAsync(ct))
            resolved.TryAdd(
                keyOf[asset.ContentHash],
                new GameplayAsset(keyOf[asset.ContentHash], asset.ContentHash, asset.StoragePath, asset.Name, null, asset.Id)
            );

        return resolved;
    }

    /// <summary>Every key of <paramref name="kind"/> that still has an available asset.</summary>
    public static async Task<HashSet<string>> AvailableKeysAsync(ArchiveDbContext db, AssetType kind, CancellationToken ct)
    {
        var assetHashes = Available(db, kind).Select(a => a.ContentHash);
        var stockHashes = AvailableStock(db, kind).Select(a => a.ContentHash);
        var keys = await db.GameplayKeys
            .Where(k => k.Kind == kind
                        && k.IdentityVersion == Version
                        && k.Key != null
                        && (assetHashes.Contains(k.ContentHash) || stockHashes.Contains(k.ContentHash))
            )
            .Select(k => k.Key!).Distinct().ToListAsync(ct);

        return keys.ToHashSet(StringComparer.Ordinal);
    }
}
