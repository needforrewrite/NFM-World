using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Anticheat;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Accounts;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Archive.Endpoints;

/// <summary>
/// Ranked attempts. A run and its seed are handed out before the start, and the finish is reported as
/// it happens, so the length of the run can be compared with the real time that passed.
/// </summary>
public static class TimeTrialRunEndpoints
{
    public const string NotRanked = "This replay was not recorded on a ranked run.";

    private const int MaxRunsPerMinute = 30;
    private const long MinuteMs = 60_000;
    private const long UnfinishedLifetimeMs = 2 * 60 * MinuteMs;
    public const long UploadWindowMs = 7 * 24 * 60 * MinuteMs;

    public static void MapTimeTrialRunEndpoints(this WebApplication app)
    {
        app.MapPost(
            "/anticheat/challenge",
            async (HttpContext http, ArchiveDbContext db, GuardedRequests guard, CancellationToken ct) =>
                await http.GetUserAsync(db, ct) is null
                    ? Results.Unauthorized()
                    : Results.Ok(new GuardChallengeResponse(guard.Issue()))
        ).RequireCors(CorsPolicies.CrossOrigin);

        var runs = app.MapGroup("/tt/run").RequireCors(CorsPolicies.CrossOrigin);

        runs.MapPost(
            "",
            async (
                RankedRunRequest body, HttpContext http, ArchiveDbContext db, ArchiveOptions options, GuardedRequests guard,
                GameplayKeyIndex keys, TimeProvider clock, CancellationToken ct
            ) =>
            {
                if (await http.GetUserAsync(db, ct) is not { } user)
                    return Results.Unauthorized();

                if (options.ReadOnly)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                if (guard.Check(http.Request, user, ProofPurpose.TimeTrialRun, body.StageKey, body.CarKey) is { } refused)
                    return Results.BadRequest(new { error = refused });

                if (!GameplayKeyIndex.IsKey(body.StageKey) || !GameplayKeyIndex.IsKey(body.CarKey))
                    return Results.BadRequest(new { error = "Invalid stage or car key." });

                if (await TimeTrialEndpoints.ResolveAsync(db, keys, AssetType.Stage, body.StageKey, ct) is null)
                    return Results.BadRequest(new { error = "This stage is not an archived stage." });

                if (await TimeTrialEndpoints.ResolveAsync(db, keys, AssetType.Car, body.CarKey, ct) is null)
                    return Results.BadRequest(new { error = "This car is not an archived car." });

                var now = clock.GetUtcNow().ToUnixTimeMilliseconds();

                if (await db.TimeTrialRuns.CountAsync(r => r.UserId == user.Id && r.IssuedAtUnixMs > now - MinuteMs, ct)
                    >= MaxRunsPerMinute)
                    return Results.Json(
                        new { error = "Too many attempts in one minute. Wait a moment." },
                        statusCode: StatusCodes.Status429TooManyRequests
                    );

                await db.TimeTrialRuns
                .Where(r => r.FinishedAtUnixMs == null && r.IssuedAtUnixMs < now - UnfinishedLifetimeMs
                            || r.FinishedAtUnixMs < now - UploadWindowMs
                )
                .ExecuteDeleteAsync(ct);

                var run = new TimeTrialRun
                {
                    RunId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
                    UserId = user.Id,
                    StageKey = body.StageKey,
                    CarKey = body.CarKey,
                    Seed = RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue),
                    IssuedAtUnixMs = now
                };
                db.TimeTrialRuns.Add(run);
                await db.SaveChangesAsync(ct);

                return Results.Ok(new RankedRunResponse(run.RunId, run.Seed));
            }
        );

        runs.MapPost(
            "/{runId}/finish",
            async (
                string runId, RankedRunFinishRequest body, HttpContext http, ArchiveDbContext db, ArchiveOptions options,
                GuardedRequests guard, TimeProvider clock, CancellationToken ct
            ) =>
            {
                if (await http.GetUserAsync(db, ct) is not { } user)
                    return Results.Unauthorized();

                if (options.ReadOnly)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                var ticks = body.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);

                if (guard.Check(http.Request, user, ProofPurpose.TimeTrialFinish, runId, ticks, body.Digest ?? "") is { } refused)
                    return Results.BadRequest(new { error = refused });

                var run = await db.TimeTrialRuns.FirstOrDefaultAsync(r => r.RunId == runId && r.UserId == user.Id, ct);

                if (run is null || !GameplayKeyIndex.IsKey(body.Digest))
                    return Results.BadRequest(new { error = NotRanked });

                // The answer to a first report may have been lost on the way.
                if (run.FinishedAtUnixMs is not null)
                    return run.Ticks == body.Ticks && run.Digest == body.Digest
                        ? Results.Ok(new { status = "finished" })
                        : Results.BadRequest(new { error = NotRanked });

                var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
                var length = body.Ticks / (double)Physics.TargetTps;
                var elapsed = (now - run.IssuedAtUnixMs) / 1000.0;

                // Faster than real time is a speedup or a prepared run, slower is slow motion. The slack
                // covers the countdown and a slow connection.
                if (body.Ticks <= 0 || elapsed < length - 0.5 || elapsed > length * 1.05 + 15)
                    return Results.BadRequest(new { error = "This run's time did not match real time." });

                var updated = await db.TimeTrialRuns
                    .Where(r => r.Id == run.Id && r.FinishedAtUnixMs == null)
                    .ExecuteUpdateAsync(
                        set => set.SetProperty(r => r.FinishedAtUnixMs, now)
                            .SetProperty(r => r.Ticks, body.Ticks)
                            .SetProperty(r => r.Digest, body.Digest),
                        ct
                    );

                return updated == 1
                    ? Results.Ok(new { status = "finished" })
                    : Results.BadRequest(new { error = NotRanked });
            }
        );
    }
}
