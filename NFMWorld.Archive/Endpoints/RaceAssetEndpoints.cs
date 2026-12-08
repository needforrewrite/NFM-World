using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Endpoints;

internal static class RaceAssetEndpoints
{
    private const string Route = "/assets/race-lease";
    private static readonly TimeSpan LeaseLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FinishGrace = TimeSpan.FromMinutes(2);

    private sealed record LeaseRequest(Guid MatchKey, string[]? Hashes, bool Release);

    public static void MapRaceAssetEndpoints(this WebApplication app) => app.MapPost(Route, UpdateAsync);

    private static async Task<IResult> UpdateAsync(
        HttpRequest request,
        ArchiveDbContext db,
        FileStorage storage,
        TrustedServerAuth auth,
        CancellationToken ct
    )
    {
        byte[] body;

        try
        {
            body = await TrustedServerAuth.ReadBodyAsync(request, 32 * 1024, ct);
        }
        catch (InvalidDataException)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        if (auth.Verify("POST", Route, body, request.Headers.Authorization, out _) is not null)
            return Results.Unauthorized();

        LeaseRequest? lease;

        try
        {
            lease = JsonSerializer.Deserialize<LeaseRequest>(body, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        if (lease is null || lease.MatchKey == Guid.Empty)
            return Results.BadRequest();

        var now = DateTimeOffset.UtcNow;
        var expires = now.Add(LeaseLifetime).ToUnixTimeMilliseconds();
        var match = db.RaceAssetLeases.Where(row => row.MatchKey == lease.MatchKey);

        if (lease.Release)
        {
            var finish = now.Add(FinishGrace).ToUnixTimeMilliseconds();
            await match.Where(row => !row.Released).ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.Released, true)
                    .SetProperty(row => row.ExpiresAtUnixMs, row => row.ExpiresAtUnixMs < finish ? row.ExpiresAtUnixMs : finish),
                ct
            );

            return Results.NoContent();
        }

        if (lease.Hashes is null)
        {
            var renewed = await match.Where(row => !row.Released && row.ExpiresAtUnixMs > now.ToUnixTimeMilliseconds())
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ExpiresAtUnixMs, expires), ct);

            return renewed > 0 ? Results.NoContent() : Results.NotFound();
        }

        if (lease.Hashes.Length == 0
            || lease.Hashes.Length > MatchGameplayInfo.MaxPlayers + 1
            || lease.Hashes.Any(hash => !ContentHashes.IsCanonical(hash)))
            return Results.BadRequest();

        var hashes = lease.Hashes.Select(ContentHashes.Normalize).ToHashSet(StringComparer.Ordinal);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var existing = await match.ToListAsync(ct);

        if (existing.Count > 0)
            return existing.All(row => !row.Released && row.ExpiresAtUnixMs > now.ToUnixTimeMilliseconds())
                   && hashes.SetEquals(existing.Select(row => row.ContentHash))
                ? Results.NoContent()
                : Results.Conflict();

        var uploads = await db.Assets.Listed().Where(asset => hashes.Contains(asset.ContentHash)
                                                              && (asset.Type == AssetType.Car || asset.Type == AssetType.Stage)
        ).ToListAsync(ct);
        var stock = await db.StockAssets.Where(asset => hashes.Contains(asset.ContentHash)
                                                        && asset.IsListed
                                                        && asset.Type == AssetType.Car
        ).ToListAsync(ct);

        foreach (var hash in hashes)
        {
            var upload = uploads.FirstOrDefault(asset => asset.ContentHash == hash);
            var shipped = stock.FirstOrDefault(asset => asset.ContentHash == hash);
            var path = upload?.StoragePath ?? shipped?.StoragePath;

            if (path is null || !storage.Exists(path))
                return Results.NotFound();

            db.RaceAssetLeases.Add(new RaceAssetLease
            {
                MatchKey = lease.MatchKey,
                ContentHash = hash,
                StoragePath = path,
                AssetId = upload?.Id,
                StockGameId = upload is null ? shipped?.GameId : null,
                ExpiresAtUnixMs = expires
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return Results.NoContent();
    }

    public static Task<string?> FindRetainedPathAsync(ArchiveDbContext db, string hash, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return db.RaceAssetLeases.Where(row => row.ContentHash == hash
                                               && row.ExpiresAtUnixMs > now
                                               && (db.Assets.Any(
                                                   asset => asset.Id == row.AssetId
                                                            && asset.IsPublic
                                                            && !asset.IsTakedown
                                                            && asset.ReviewStatus != AssetReviewStatus.Rejected
                                               )
                                                   || db.StockAssets.Any(
                                                       asset => asset.GameId == row.StockGameId
                                                                && asset.IsListed
                                                                && asset.Type
                                                                == AssetType.Car
                                                   ))
        )
            .Select(row => row.StoragePath).FirstOrDefaultAsync(ct);
    }
}
