using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Accounts;

namespace NFMWorld.Archive.Endpoints;

public static class CampaignEndpoints
{
    // CompleteAsync owns its transaction, so parallel posts are serialized here instead.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static void MapCampaignEndpoints(this WebApplication app)
        => app.MapPost("/campaign/complete", CompleteAsync).RequireCors(CorsPolicies.CrossOrigin);

    private static async Task<IResult> CompleteAsync(
        CampaignCompleteRequest request,
        HttpContext http,
        ArchiveDbContext db,
        ArchiveOptions options,
        CancellationToken ct
    )
    {
        if (string.IsNullOrEmpty(AuthEndpoints.BearerToken(http)) || await http.GetUserAsync(db, ct) is not { } user)
            return Results.Unauthorized();

        if (request.Campaign is not (CampaignRewards.Nfm1 or CampaignRewards.Nfm2) || request.RunId == Guid.Empty)
            return Results.BadRequest();

        var runKey = $"campaign_run:{request.RunId:N}";
        var cooldownKey = "campaign_at:" + request.Campaign;
        await Gate.WaitAsync(ct);

        try
        {
            var stats = await db.UserStats.AsNoTracking()
                .Where(s => s.UserId == user.Id && (s.Key == runKey || s.Key == cooldownKey))
                .ToDictionaryAsync(s => s.Key, s => s.Value, ct);

            if (stats.ContainsKey(runKey))
                return Results.Ok();

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var last = stats.GetValueOrDefault(cooldownKey);

            if (last > 0 && now - last < options.CampaignCooldown.TotalSeconds)
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);

            await CampaignRewards.CompleteAsync(db, user.Id, request.Campaign, ct);
            await MatchRewards.AddStatAsync(db, user.Id, runKey, 1, ct);

            (string Goal, bool Met)[] goals =
            [
                ("starters", request.StartersOnly), ("pacifist", request.Pacifist),
                ("nimi", request.OnlyCar == "nfmm/nimi")
            ];
            foreach (var (goal, met) in goals)
                if (met)
                    await MatchRewards.AddStatAsync(db, user.Id, $"{RaceGoals.Prefix}{request.Campaign}_{goal}", 1, ct);

            await MatchRewards.GrantAchievementsAsync(db, user.Id, ct);
            await MatchRewards.AddStatAsync(db, user.Id, cooldownKey, now - last, ct);

            return Results.Ok();
        }
        finally
        {
            Gate.Release();
        }
    }
}
