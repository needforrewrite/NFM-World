using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Inventory;

/// <summary>Grants and reads. Every write here is safe to repeat.</summary>
public static class CosmeticInventory
{
    public const string SupporterCodePrefix = "NFMW-";
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int SupporterCodeLength = 10;

    /// <summary>True when the user did not already own the item.</summary>
    public static async Task<bool> GrantAsync(
        ArchiveDbContext db,
        int userId,
        int itemId,
        CosmeticSource source,
        CancellationToken ct,
        bool seen = false
    )
    {
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "InventoryItems" ("UserId", "ItemId", "Source", "GrantedAt", "Seen")
             VALUES ({userId}, {itemId}, {source.ToString()}, {DateTimeOffset.UtcNow}, {seen})
             ON CONFLICT ("UserId", "ItemId") DO NOTHING
             """,
            ct
        )
                       > 0;
        if (inserted && !seen)
            InventoryChanges.Signal(userId);

        return inserted;
    }

    public static async Task<CosmeticAccount> AccountAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var accounts = db.CosmeticAccounts.AsNoTracking();

        if (await accounts.FirstOrDefaultAsync(a => a.UserId == userId, ct) is { } existing)
            return existing;

        var code = SupporterCodePrefix + RandomNumberGenerator.GetString(CodeAlphabet, SupporterCodeLength);
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "CosmeticAccounts" ("UserId", "MadnessPoints", "Supporter", "SupporterCode")
             VALUES ({userId}, 0, 0, {code})
             ON CONFLICT ("UserId") DO NOTHING
             """,
            ct
        );

        return await accounts.FirstAsync(a => a.UserId == userId, ct);
    }

    /// <summary>Supporters also receive donator items added after their donation.</summary>
    private static async Task SyncSupporterAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var source = nameof(CosmeticSource.Donator);

        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "InventoryItems" ("UserId", "ItemId", "Source", "GrantedAt", "Seen")
             SELECT {userId}, "Id", {source}, {DateTimeOffset.UtcNow}, 0 FROM "CosmeticItems"
             WHERE "Source" = {source} AND "Enabled"
             ON CONFLICT ("UserId", "ItemId") DO NOTHING
             """,
            ct
        );
        if (inserted > 0)
            InventoryChanges.Signal(userId);
    }

    public static async Task MakeSupporterAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        await AccountAsync(db, userId, ct);
        await db.CosmeticAccounts.Where(a => a.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Supporter, true), ct);
        await SyncSupporterAsync(db, userId, ct);
    }

    public static async Task<CosmeticItem[]> OwnedAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var tiers = await db.RaritiesAsync(ct);

        return [.. (await EntriesAsync(db, userId, ct)).Select(entry => entry.Item.ToItem(tiers))];
    }

    private static async Task<List<InventoryEntry>> EntriesAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        if (await db.CosmeticAccounts.AnyAsync(a => a.UserId == userId && a.Supporter, ct))
            await SyncSupporterAsync(db, userId, ct);

        return await db.InventoryItems.AsNoTracking()
            .Include(e => e.Item)
            .Where(e => e.UserId == userId)
            .OrderBy(e => e.ItemId)
            .ToListAsync(ct);
    }

    private static OwnedItemInfo Owned(InventoryEntry entry)
    {
        var achievement = entry.Source == CosmeticSource.Achievement
            ? new AchievementInfo(
                entry.Item.AchievementName ?? "Achievement",
                AchievementStats.Goal(entry.Item.AchievementStat, entry.Item.AchievementThreshold)
            )
            : null;

        return new OwnedItemInfo(
            entry.ItemId,
            achievement is null ? From(entry.Source) : $"{achievement.Name} ({achievement.Goal})",
            !entry.Seen,
            achievement
        );
    }

    private static string From(CosmeticSource source) => source switch
    {
        CosmeticSource.Campaign => "Campaign reward",
        CosmeticSource.Donator => "Supporter item",
        CosmeticSource.Event => "Event drop",
        CosmeticSource.AdminGrant => "Gift from the staff",
        CosmeticSource.Dev => "Raced with a developer",
        _ => "Race drop"
    };

    public static async Task<AchievementsResponse> AchievementsAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var tiers = await db.RaritiesAsync(ct);
        var rows = await db.CosmeticItems.AsNoTracking()
            .Where(i => i.Enabled && i.Source == CosmeticSource.Achievement)
            .OrderBy(i => i.Id)
            .Select(i => new
                {
                    Item = i,
                    Progress = db.UserStats.Where(s => s.UserId == userId && s.Key == i.AchievementStat)
                        .Select(s => s.Value).FirstOrDefault(),
                    UnlockedAt = db.InventoryItems.Where(e => e.UserId == userId && e.ItemId == i.Id)
                        .Select(e => (DateTimeOffset?)e.GrantedAt).FirstOrDefault()
                }
            )
            .ToListAsync(ct);

        return new AchievementsResponse(
            [
                .. rows.Select(row => new AchievementEntry(
                        row.Item.ToItem(tiers),
                        row.Item.AchievementName ?? row.Item.Name,
                        AchievementStats.Goal(row.Item.AchievementStat, row.Item.AchievementThreshold),
                        Math.Min(row.Progress, row.Item.AchievementThreshold),
                        row.Item.AchievementThreshold,
                        row.UnlockedAt.HasValue,
                        row.UnlockedAt
                    )
                )
            ]
        );
    }

    public static async Task<InventoryResponse> ResponseAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var account = await AccountAsync(db, userId, ct);
        var tiers = await db.RaritiesAsync(ct);
        var entries = await EntriesAsync(db, userId, ct);
        var duplicate = await db.DropLog.AsNoTracking()
            .Where(d => d.UserId == userId && d.Duplicate)
            .OrderByDescending(d => d.Id)
            .Join(db.CosmeticItems, d => d.ItemId, i => i.Id, (d, i) => new { Item = i, d.Points })
            .FirstOrDefaultAsync(ct);

        return new InventoryResponse(
            [.. entries.Select(entry => entry.Item.ToItem(tiers))],
            account.MadnessPoints,
            account.Supporter,
            account.SupporterCode,
            [.. entries.Select(Owned)],
            duplicate is null ? null : new DuplicateDrop(duplicate.Item.ToItem(tiers), duplicate.Points)
        );
    }
}
