using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Endpoints;

public sealed record TimeTrialEntry(
    int Id,
    string Username,
    int TotalTicks,
    int ReplayVersion,
    DateTimeOffset CreatedAt,
    string ReplayUrl
);

/// <summary>One replay in the public browser; carries what the client needs to open it.</summary>
public sealed record TimeTrialReplayEntry(
    int Id,
    string Username,
    string StageName,
    string CarName,
    string StageKey,
    string CarKey,
    int TotalTicks,
    int ReplayVersion,
    DateTimeOffset CreatedAt
);

public sealed record TimeTrialReplayPage(IReadOnlyList<TimeTrialReplayEntry> Items, int? NextCursor);

/// <summary>
/// Time-trial upload and leaderboards.
///
/// A submitted replay is ranked only by the tick count the validator's simulation produces, never
/// by a number the client sends. The replay's embedded stage and car are only keyed (a hash of what
/// the simulation reads), never simulated: the archive resolves a server-owned asset with the same
/// gameplay key and simulates the replay against that. Boards group on those keys, so cosmetic
/// edits to a stage or car (music, paint, weather) keep its board, while a gameplay change starts a
/// new one.
/// </summary>
public static class TimeTrialEndpoints
{
    public const string OutOfDate = "This game version is out of date. Update the game to use time trial leaderboards.";

    public static void MapTimeTrialEndpoints(this WebApplication app)
    {
        var tt = app.MapGroup("/tt").RequireCors(CorsPolicies.CrossOrigin);

        tt.MapPost(
            "/upload",
            async (
                HttpRequest request, ArchiveDbContext db, ValidatorRunner validator, GameplayKeyIndex keys,
                FileStorage storage, TimeTrialAnnouncements announcements, HttpContext http, CancellationToken ct
            ) =>
            {
                var user = await http.GetUserAsync(db, ct);

                if (user is null)
                    return Results.Unauthorized();

                if (!request.HasFormContentType)
                    return Results.BadRequest(new { error = "Expected a multipart upload." });

                var form = await request.ReadFormAsync(ct);
                var file = form.Files["file"];

                if (file is null)
                    return Results.BadRequest(new { error = "Missing replay." });

                if (file.Length > RadpackLimits.MaxTimeTrialBytes)
                    return Results.BadRequest(new { error = "Replay exceeds the size limit." });

                // Stored first, then validated, so the file that is simulated is byte-for-byte the
                // file that later gets served. The name is content-addressed, so a rejected replay
                // leaves nothing behind once it is deleted.
                await using var received = file.OpenReadStream();
                var (_, relative, _) = await storage.PutAsync(received, RadpackLimits.MaxTimeTrialBytes, ct);
                var path = Path.Combine(storage.Root, relative);

                async Task<IResult> Refuse(string error)
                {
                    // A replay or asset already stored under the same bytes must not lose its file.
                    await storage.DeleteIfUnreferencedAsync(relative, db, ct);

                    return Results.BadRequest(new { error });
                }

                var identity = await validator.RunAsync("tt-keys", [path], ct);

                if (!identity.Ok
                    || identity.Output is not { } info
                    || info.GetProperty("stageKey").GetString() is not { } stageKey
                    || info.GetProperty("carKey").GetString() is not { } carKey)
                    return await Refuse(identity.Error ?? "The replay could not be read.");

                if (!info.TryGetProperty("replayVersion", out var version)
                    || version.GetInt32()
                    != SavedTimeTrial
                    .CURRENT_VERSION)
                    return await Refuse("This replay was recorded on another version of the game and cannot be ranked.");

                var stageAsset = await ResolveAsync(db, keys, AssetType.Stage, stageKey, ct);

                if (stageAsset is null)
                    return await Refuse(
                        await db.TimeTrials.AnyAsync(t => t.StageKey == stageKey, ct)
                            ? "This stage is not an archived stage: it has been updated, so times on the old version are closed."
                            : "This stage is not an archived stage."
                    );

                var carAsset = await ResolveAsync(db, keys, AssetType.Car, carKey, ct);

                if (carAsset is null)
                    return await Refuse(
                        await db.TimeTrials.AnyAsync(t => t.CarKey == carKey, ct)
                            ? "This car is not an archived car: it has been updated, so times on the old version are closed."
                            : "This car is not an archived car."
                    );

                var result = await validator.RunAsync(
                    "tt-sim",
                    [
                        path, stageAsset.Name, carAsset.Name,
                        Path.Combine(storage.Root, stageAsset.StoragePath), Path.Combine(storage.Root, carAsset.StoragePath)
                    ],
                    ct
                );

                if (!result.Ok)
                    return await Refuse(result.Error ?? "The replay could not be validated.");

                // The simulation is the authority on the time; a replay that does not reproduce its
                // own tick count is refused, not stored.

                if (result.Output is not { } output
                    || !output.TryGetProperty("elapsedTicks", out var elapsed)
                    || !output.TryGetProperty("expectedTicks", out var expected)
                    || elapsed.GetInt32() != expected.GetInt32())
                    return await Refuse("The replay did not reproduce its own time.");

                if (!output.TryGetProperty("replayVersion", out var replayVersion))
                    return await Refuse("The replay did not report its version.");

                // A replay is downloadable by anyone, so it only keeps what its uploader may wear.
                var owned = await CosmeticInventory.OwnedAsync(db, user.Id, ct);

                if (ReplayCosmetics.Restrict(await File.ReadAllBytesAsync(path, ct), owned) is { } restricted)
                {
                    var submitted = relative;
                    (_, relative, _) = await storage.PutAsync(restricted, ct);
                    await storage.DeleteIfUnreferencedAsync(submitted, db, ct);
                }

                var totalTicks = elapsed.GetInt32();
                var existing = await db.TimeTrials
                    .FirstOrDefaultAsync(t => t.UserId == user.Id && t.StageKey == stageKey && t.CarKey == carKey, ct);

                // One entry per (user, stage, car): a slower retry keeps the old time rather than
                // replacing it, so a player cannot lose a good time by retrying. An outdated entry
                // is not ranked, so any current run replaces it. An entry invalidated by a removed
                // stage or car becomes rankable again now that both resolve.

                if (existing is not null
                    && existing.IsValid
                    && existing.ReplayVersion == SavedTimeTrial.CURRENT_VERSION
                    && existing.TotalTicks <= totalTicks)
                {
                    await storage.DeleteIfUnreferencedAsync(relative, db, ct);

                    return Results.Ok(new { status = "kept existing faster time", existing.TotalTicks });
                }

                TimeTrial saved;
                int? previousTicks = null;

                if (existing is not null)
                {
                    // Only a ranked previous time is an improvement baseline; an outdated or
                    // invalidated row was not on the board.
                    if (existing.IsValid && existing.ReplayVersion == SavedTimeTrial.CURRENT_VERSION)
                        previousTicks = existing.TotalTicks;

                    var previous = existing.StoragePath;
                    existing.StageHash = stageAsset.ContentHash;
                    existing.CarHash = carAsset.ContentHash;
                    existing.StageName = stageAsset.Name;
                    existing.CarName = carAsset.Name;
                    existing.TotalTicks = totalTicks;
                    existing.StoragePath = relative;
                    existing.ReplayVersion = replayVersion.GetInt32();
                    existing.CreatedAt = DateTimeOffset.UtcNow;
                    existing.IsValid = true;
                    saved = existing;
                    await db.SaveChangesAsync(ct);

                    // The swap is saved first, so the delete can see the row's new path and leave
                    // the replacement alone: a re-upload of the same recording lands on the same path.
                    if (!string.Equals(previous, relative, StringComparison.Ordinal))
                        await storage.DeleteIfUnreferencedAsync(previous, db, ct);
                }
                else
                {
                    saved = new TimeTrial
                    {
                        UserId = user.Id,
                        StageHash = stageAsset.ContentHash,
                        CarHash = carAsset.ContentHash,
                        StageKey = stageKey,
                        CarKey = carKey,
                        StageName = stageAsset.Name,
                        CarName = carAsset.Name,
                        TotalTicks = totalTicks,
                        StoragePath = relative,
                        ReplayVersion = replayVersion.GetInt32()
                    };
                    db.TimeTrials.Add(saved);
                    await db.SaveChangesAsync(ct);
                }

                var isBoardRecord = !await db.TimeTrials.AnyAsync(
                    t => t.Id != saved.Id
                         && t.StageKey == stageKey
                         && t.CarKey == carKey
                         && t.IsValid
                         && t.ReplayVersion == SavedTimeTrial.CURRENT_VERSION
                         && t.TotalTicks < totalTicks,
                    ct
                );
                await announcements.AnnounceAsync(
                    new TimeTrialAnnouncement(
                        user.Username,
                        stageAsset.Name,
                        carAsset.Name,
                        stageKey,
                        carKey,
                        totalTicks,
                        previousTicks,
                        isBoardRecord
                    ),
                    ct
                );

                return Results.Ok(new { status = "recorded", totalTicks });
            }
        );

        // Public: a leaderboard is the point of a time trial, and it carries no account data
        // beyond the username. Outdated replays stay browsable but are never ranked.
        tt.MapGet(
            "/leaderboard",
            async (
                ArchiveDbContext db, string? stageKey, string? carKey, int? limit, CancellationToken ct
            ) =>
            {
                // An old client sends stageHash/carHash, which no longer address a board.
                if (string.IsNullOrEmpty(stageKey) || string.IsNullOrEmpty(carKey))
                    return Results.BadRequest(new { error = OutOfDate });

                stageKey = stageKey.ToLowerInvariant();
                carKey = carKey.ToLowerInvariant();

                if (!GameplayKeyIndex.IsKey(stageKey) || !GameplayKeyIndex.IsKey(carKey))
                    return Results.BadRequest(new { error = "Invalid stage or car key." });

                return Results.Ok(
                    await db.TimeTrials
                        .Where(t => t.StageKey == stageKey
                                    && t.CarKey == carKey
                                    && t.IsValid
                                    && t.ReplayVersion == SavedTimeTrial.CURRENT_VERSION
                        )
                        .OrderBy(t => t.TotalTicks)
                        .Take(Math.Clamp(limit ?? 100, 1, 100))
                        .Select(t => new TimeTrialEntry(
                                t.Id,
                                t.User.Username,
                                t.TotalTicks,
                                t.ReplayVersion,
                                t.CreatedAt,
                                $"/tt/replay/{t.Id}"
                            )
                        )
                        .ToListAsync(ct)
                );
            }
        );

        // Public: browsing every replay carries the same data as a leaderboard - username, stage,
        // car and time - and it is what makes a replay watchable without first knowing the pair.
        tt.MapGet(
            "/replays",
            async (
                    ArchiveDbContext db, string? query, int? limit, int? after, CancellationToken ct
                ) =>
            {
                var pageSize = Math.Clamp(limit ?? 50, 1, 100);

                // A row without keys is on no board and cannot be addressed by the client.
                var q = db.TimeTrials.Where(t => t.IsValid && t.StageKey != null && t.CarKey != null);

                if (!string.IsNullOrWhiteSpace(query))
                {
                    var escaped = query.Trim();
                    q = q.Where(
                        t => EF.Functions.Like(t.StageName, "%" + escaped + "%")
                             || EF.Functions.Like(t.CarName, "%" + escaped + "%")
                             || EF.Functions.Like(t.User.Username, "%" + escaped + "%")
                    );
                }

                // Newest first by id: SQLite cannot ORDER BY a DateTimeOffset and ids follow
                // creation order, so the cursor stays stable while new replays arrive.
                if (after is { } cursor)
                    q = q.Where(t => t.Id < cursor);

                var rows = await q
                    .OrderByDescending(t => t.Id)
                    .Take(pageSize + 1)
                    .Select(
                        t => new TimeTrialReplayEntry(
                            t.Id,
                            t.User.Username,
                            t.StageName,
                            t.CarName,
                            t.StageKey!,
                            t.CarKey!,
                            t.TotalTicks,
                            t.ReplayVersion,
                            t.CreatedAt
                        )
                    )
                    .ToListAsync(ct);

                var hasMore = rows.Count > pageSize;
                var items = rows.Take(pageSize).ToList();

                // A stage or car with no available asset is an Old board, dated by its last activity.
                var stages = await GameplayKeyIndex.AvailableKeysAsync(db, AssetType.Stage, ct);
                var cars = await GameplayKeyIndex.AvailableKeysAsync(db, AssetType.Car, ct);
                var oldStages = items.Select(t => t.StageKey).Where(k => !stages.Contains(k)).Distinct().ToArray();
                var oldCars = items.Select(t => t.CarKey).Where(k => !cars.Contains(k)).Distinct().ToArray();
                var stageDates = await GameplayKeyIndex.NewestActivityAsync(db, AssetType.Stage, oldStages, ct);
                var carDates = await GameplayKeyIndex.NewestActivityAsync(db, AssetType.Car, oldCars, ct);
                var labelled = items.Select(
                    t => t with
                    {
                        StageName = stages.Contains(t.StageKey) ? t.StageName : GameplayKeyIndex.OldLabel(
                            t.StageName,
                            stageDates[t.StageKey]
                        ),
                        CarName = cars.Contains(t.CarKey) ? t.CarName : GameplayKeyIndex.OldLabel(t.CarName, carDates[t.CarKey])
                    }
                ).ToList();

                return Results.Ok(new TimeTrialReplayPage(labelled, hasMore ? items[^1].Id : null));
            }
        );

        tt.MapGet(
            "/replay/{id:int}",
            async (
                int id, ArchiveDbContext db, FileStorage storage, CancellationToken ct
            ) =>
            {
                var entry = await db.TimeTrials.FirstOrDefaultAsync(t => t.Id == id && t.IsValid, ct);

                if (entry is null)
                    return Results.NotFound();

                var stream = storage.OpenRead(entry.StoragePath);

                return stream is null
                    ? Results.NotFound()
                    : Results.File(stream, "application/octet-stream", $"replay-{id}.timetrial");
            }
        );
    }

    /// <summary>The server asset for a key; a miss fills the key index once and retries.</summary>
    private static async Task<GameplayAsset?> ResolveAsync(
        ArchiveDbContext db,
        GameplayKeyIndex keys,
        AssetType kind,
        string key,
        CancellationToken ct
    )
    {
        if (await keys.FindAsync(db, kind, key, ct) is { } found)
            return found;

        await keys.EnsureAsync(db, ct);

        return await keys.FindAsync(db, kind, key, ct);
    }
}
