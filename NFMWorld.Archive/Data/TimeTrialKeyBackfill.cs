using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Files;

namespace NFMWorld.Archive.Data;

/// <summary>
/// Gives rows recorded under content hashes their gameplay keys. The replay carries its own stage
/// and car, so no old asset is needed: <c>tt-keys</c> runs on the stored file. A row that cannot be
/// keyed keeps null keys and stays off every board. Safe on every start: only valid rows without
/// keys are considered, and a row demoted below is invalid, so it is not looked at again.
/// </summary>
public static class TimeTrialKeyBackfill
{
    public static async Task<int> RunAsync(
        ArchiveDbContext db,
        FileStorage storage,
        ValidatorRunner validator,
        ILogger logger,
        CancellationToken ct
    )
    {
        var pending = await db.TimeTrials.Where(t => t.IsValid && (t.StageKey == null || t.CarKey == null))
            .OrderBy(t => t.Id).ToListAsync(ct);

        if (pending.Count == 0)
            return 0;

        var keyed = new List<(TimeTrial Row, string StageKey, string CarKey)>();

        foreach (var row in pending)
        {
            if (!storage.Exists(row.StoragePath))
                continue;

            var result = await validator.RunAsync("tt-keys", [Path.Combine(storage.Root, row.StoragePath)], ct);

            if (!result.Ok
                || result.Output is not { } output
                || output.GetProperty("stageKey").GetString() is not { } stageKey
                || output.GetProperty("carKey").GetString() is not { } carKey
                || !GameplayKeyIndex.IsKey(stageKey)
                || !GameplayKeyIndex.IsKey(carKey))
            {
                logger.LogInformation("Time trial {Id} cannot be keyed: {Error}", row.Id, result.Error);

                continue;
            }

            keyed.Add((row, stageKey, carKey));
        }

        var taken = (await db.TimeTrials.Where(t => t.StageKey != null && t.CarKey != null)
            .Select(t => new { t.UserId, StageKey = t.StageKey!, CarKey = t.CarKey! }).ToListAsync(ct))
            .Select(t => (t.UserId, t.StageKey, t.CarKey)).ToHashSet();
        var assigned = 0;

        // One row per (user, stage, car) may hold the keys, e.g. two builds of one stock stage:
        // the best current-version valid row wins, the rest stay as unranked history.
        foreach (var group in keyed.GroupBy(k => (k.Row.UserId, k.StageKey, k.CarKey)))
        {
            var ordered = group
                .OrderByDescending(k => k.Row.ReplayVersion == SavedTimeTrial.CURRENT_VERSION && k.Row.IsValid)
                .ThenBy(k => k.Row.TotalTicks)
                .ThenBy(k => k.Row.Id)
                .ToList();
            var claimed = taken.Contains(group.Key);

            for (var i = 0; i < ordered.Count; i++)
            {
                var (row, stageKey, carKey) = ordered[i];

                if (i == 0 && !claimed)
                {
                    row.StageKey = stageKey;
                    row.CarKey = carKey;
                    assigned++;
                }
                else
                {
                    row.IsValid = false;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Keyed {Count} time trials", assigned);

        return assigned;
    }
}
