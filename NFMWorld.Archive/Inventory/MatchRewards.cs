using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Inventory;

/// <summary>
/// Stats, achievements and drops for one reported match. The caller owns the transaction and has
/// already rejected a repeated match key.
/// </summary>
public static class MatchRewards
{
    private const int MaxCount = 10_000;
    private const int MaxKeyName = 100;

    public static async Task ApplyAsync(
        ArchiveDbContext db,
        ArchiveOptions options,
        MatchResultRequest match,
        IReadOnlyDictionary<int, User> users,
        CancellationToken ct
    )
    {
        var humans = match.Players
            .Where(p => !p.IsBot && p.AccountId is { } id && users.ContainsKey(id))
            .DistinctBy(p => p.AccountId)
            .ToArray();

        // Playing alone or against bots earns nothing.
        if (humans.Length < 2)
            return;

        foreach (var player in humans)
        {
            await RecordStatsAsync(db, match, player, users, ct);
            await GrantAchievementsAsync(db, player.AccountId!.Value, ct);
        }

        if (!match.DropEligible)
            return;

        if (humans.Any(p => users[p.AccountId!.Value].IsAdmin))
        {
            var rewards = await db.CosmeticItems.Where(i => i.Enabled && i.Source == CosmeticSource.Dev)
                .Select(i => i.Id)
                .ToListAsync(ct);

            foreach (var player in humans)
            foreach (var id in rewards)
                await CosmeticInventory.GrantAsync(db, player.AccountId!.Value, id, CosmeticSource.Dev, ct);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var pool = await db.CosmeticItems.AsNoTracking()
            .Where(i => i.Enabled
                        && (i.Source == CosmeticSource.Drop
                            || i.Source == CosmeticSource.Event
                            && (i.EventStartsAtUnixMs == null || i.EventStartsAtUnixMs <= now)
                            && (i.EventEndsAtUnixMs == null || i.EventEndsAtUnixMs > now))
            )
            .ToListAsync(ct);

        if (pool.Count == 0)
            return;

        foreach (var player in humans.Where(p => p.FinishPosition == 0))
            await DropAsync(db, options, match.MatchKey, player.AccountId!.Value, pool, now, ct);
    }

    private static async Task DropAsync(
        ArchiveDbContext db,
        ArchiveOptions options,
        string matchKey,
        int userId,
        List<CosmeticDefinition> pool,
        long now,
        CancellationToken ct
    )
    {
        var dayAgo = now - (long)TimeSpan.FromDays(1).TotalMilliseconds;
        var recent = await db.DropLog.Where(d => d.UserId == userId && d.GrantedAtUnixMs > dayAgo)
            .Select(d => d.GrantedAtUnixMs)
            .ToListAsync(ct);

        if (recent.Count >= options.DropDailyLimit
            || recent.Count > 0 && now - recent.Max() < options.DropCooldown.TotalMilliseconds
            || Random.Shared.NextDouble() >= options.DropChance)
            return;

        var item = Pick(pool);
        var duplicate = !await CosmeticInventory.GrantAsync(db, userId, item.Id, item.Source, ct);
        var points = 0;

        if (duplicate)
        {
            points = CosmeticInventory.DuplicatePoints(item.Rarity);
            await CosmeticInventory.AccountAsync(db, userId, ct);
            await db.CosmeticAccounts.Where(a => a.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.MadnessPoints, a => a.MadnessPoints + points), ct);
        }

        db.DropLog.Add(
            new DropLog
            {
                UserId = userId,
                MatchKey = matchKey,
                ItemId = item.Id,
                Duplicate = duplicate,
                Points = points,
                GrantedAtUnixMs = now
            }
        );
        await db.SaveChangesAsync(ct);
    }

    private static int Weight(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => 100,
        ItemRarity.Uncommon => 40,
        ItemRarity.Rare => 15,
        _ => 3
    };

    private static CosmeticDefinition Pick(List<CosmeticDefinition> pool)
    {
        var roll = Random.Shared.Next(pool.Sum(i => Weight(i.Rarity)));

        foreach (var item in pool)
        {
            roll -= Weight(item.Rarity);

            if (roll < 0)
                return item;
        }

        return pool[^1];
    }

    private static async Task RecordStatsAsync(
        ArchiveDbContext db,
        MatchResultRequest match,
        ResultPlayer player,
        IReadOnlyDictionary<int, User> users,
        CancellationToken ct
    )
    {
        var userId = player.AccountId!.Value;
        var won = player.FinishPosition == 0;
        var kills = Math.Clamp(player.Kills, 0, MaxCount);
        var checkpoints = Math.Clamp(player.Checkpoints, 0, MaxCount);

        Task Add(string key, long amount = 1) => AddStatAsync(db, userId, key, amount, ct);

        await Add("games");
        if (won)
            await Add("wins");

        RaceConstraint? constraint = match.Gamemode == DefaultGamemodes.Deathmatch
            ? new RaceConstraint(Racing: false, Wasting: true)
            : match.Constraint is not null || match.Gamemode == DefaultGamemodes.PvP
                ? RaceConstraint.From(match.Constraint)
                : null;
        var wastedWin = false;

        if (constraint is { Racing: true, Wasting: false })
        {
            await Add("races");
            if (won)
                await Add("race_wins");
        }
        else if (constraint is { Racing: false, Wasting: true })
        {
            await Add("wasting_games");

            if (won)
            {
                await Add("wasting_wins");
                wastedWin = true;
            }
        }
        else if (constraint is not null)
        {
            await Add("both_games");

            if (won)
            {
                // Results do not say how a combined race was won: everyone else dying means wasting.
                wastedWin = kills > 0 && match.Players.All(p => p.FinishPosition == 0 || p.Deaths > 0);
                await Add(wastedWin ? "both_wins_waster" : "both_wins_racer");
            }
        }

        // A mode without a constraint, such as Rocket, counts as neither.
        var wonByRacing = won && constraint is { Racing: true } && !wastedWin;
        if (wonByRacing)
            await Add("won_racing");
        if (wastedWin)
            await Add("won_wasting");

        foreach (var (feat, count) in player.Feats ?? [])
            if (Enum.TryParse<RaceFeat>(feat, out var known) && known.ToString() == feat)
                await Add("feat:" + feat, Math.Clamp(count, 0, MaxCount));

        foreach (var goal in RaceGoals.Earned(match, player, wonByRacing, wastedWin))
            await Add(RaceGoals.Prefix + goal);

        // No teams yet, so "outnumbered" is one against three or more.
        if (wastedWin && match.Players.Length >= 4)
            await Add("outnumbered_waster_wins");

        await Add("kills", kills);
        await Add("deaths", Math.Clamp(player.Deaths, 0, MaxCount));
        await Add("checkpoints", checkpoints);

        if (player.CarName is { Length: > 0 and <= MaxKeyName } car)
        {
            await Add("wastes:car:" + car, kills);
            await Add("checkpoints:car:" + car, checkpoints);
        }

        if (match.StageName is { Length: > 0 and <= MaxKeyName } stage)
        {
            await Add("stage_played:" + stage);
            if (won)
                await Add("stage_wins:" + stage);
        }

        foreach (var victims in (player.Killed ?? []).Take(MaxCount).GroupBy(id => id))
            if (victims.Key != userId && users.ContainsKey(victims.Key))
                await Add("wasted:" + victims.Key, victims.Count());

        if (!won)
            foreach (var winner in match.Players.Where(p => p is { FinishPosition: 0, IsBot: false }))
                if (winner.AccountId is { } winnerId && winnerId != userId && users.ContainsKey(winnerId))
                    await Add("lost_to:" + winnerId);
    }

    internal static async Task AddStatAsync(
        ArchiveDbContext db,
        int userId,
        string key,
        long amount,
        CancellationToken ct
    )
    {
        if (amount <= 0)
            return;

        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "UserStats" ("UserId", "Key", "Value") VALUES ({userId}, {key}, {amount})
             ON CONFLICT ("UserId", "Key") DO UPDATE SET "Value" = "Value" + excluded."Value"
             """,
            ct
        );
    }

    internal static async Task GrantAchievementsAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var earned = await db.CosmeticItems
            .Where(i => i.Enabled
                        && i.Source == CosmeticSource.Achievement
                        && db.UserStats.Any(
                            s => s.UserId == userId
                                 && s.Key == i.AchievementStat
                                 && s.Value >= i.AchievementThreshold
                        )
                        && !db.InventoryItems.Any(e => e.UserId == userId && e.ItemId == i.Id)
            )
            .Select(i => i.Id)
            .ToListAsync(ct);

        foreach (var id in earned)
            await CosmeticInventory.GrantAsync(db, userId, id, CosmeticSource.Achievement, ct);
    }
}
