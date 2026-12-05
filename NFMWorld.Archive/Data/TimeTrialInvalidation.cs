using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive.Data;

/// <summary>
/// A replay is ranked against a stage and car identified by gameplay key. Two different events
/// touch those keys:
/// a replacement never invalidates anything, because the replaced content's key simply stops
/// having an available asset and its board becomes "Old" (derived, see
/// <see cref="GameplayKeyIndex.AvailableKeysAsync"/>); a removal (delete, takedown, unlist, reject)
/// invalidates the replays whose key lost its last available asset, so a removed asset stops being
/// served. Rows are kept either way so the player's history does not disappear.
/// </summary>
public static class TimeTrialInvalidation
{
    /// <summary>
    /// After new bytes replaced an asset's: keys the new content so an identical replacement keeps
    /// its board current instead of reading as Old. Invalidates nothing.
    /// </summary>
    public static async Task RefreshKeysAfterReplacementAsync(ArchiveDbContext db, CancellationToken ct)
    {
        if (db.KeyIndex is { } index)
            await index.EnsureAsync(db, ct);
    }

    /// <summary>
    /// After <paramref name="contentHash"/> stopped being an available asset: invalidates valid rows
    /// whose stage or car key came from that content and no longer has any available asset. Rows on
    /// keys that were already Old for other reasons are left alone.
    /// </summary>
    public static async Task<int> InvalidateForRemovedAsync(ArchiveDbContext db, string contentHash, CancellationToken ct)
    {
        await RefreshKeysAfterReplacementAsync(db, ct);

        var cached = await db.GameplayKeys
            .Where(k => k.ContentHash == contentHash && k.IdentityVersion == GameplayKeyIndex.Version && k.Key != null)
            .Select(k => new { k.Kind, Key = k.Key! }).ToListAsync(ct);
        var recorded = await db.TimeTrials
            .Where(t => t.StageHash == contentHash || t.CarHash == contentHash)
            .Select(t => new { t.StageHash, t.StageKey, t.CarHash, t.CarKey }).ToListAsync(ct);
        var stageKeys = cached.Where(k => k.Kind == AssetType.Stage).Select(k => k.Key)
            .Concat(recorded.Where(t => t.StageHash == contentHash && t.StageKey != null).Select(t => t.StageKey!))
            .ToHashSet(StringComparer.Ordinal);
        var carKeys = cached.Where(k => k.Kind == AssetType.Car).Select(k => k.Key)
            .Concat(recorded.Where(t => t.CarHash == contentHash && t.CarKey != null).Select(t => t.CarKey!))
            .ToHashSet(StringComparer.Ordinal);

        stageKeys.ExceptWith(await GameplayKeyIndex.AvailableKeysAsync(db, AssetType.Stage, ct));
        carKeys.ExceptWith(await GameplayKeyIndex.AvailableKeysAsync(db, AssetType.Car, ct));

        if (stageKeys.Count == 0 && carKeys.Count == 0)
            return 0;

        var rows = await db.TimeTrials
            .Where(t => t.IsValid && (stageKeys.Contains(t.StageKey!) || carKeys.Contains(t.CarKey!)))
            .ToListAsync(ct);

        foreach (var row in rows)
            row.IsValid = false;

        await db.SaveChangesAsync(ct);

        return rows.Count;
    }
}
