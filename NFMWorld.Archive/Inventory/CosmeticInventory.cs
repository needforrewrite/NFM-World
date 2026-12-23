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

    public static int DuplicatePoints(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => 10,
        ItemRarity.Uncommon => 25,
        ItemRarity.Rare => 60,
        _ => 150
    };

    public static int Price(ItemRarity rarity) => DuplicatePoints(rarity) * 10;

    /// <summary>True when the user did not already own the item.</summary>
    public static async Task<bool> GrantAsync(
        ArchiveDbContext db,
        int userId,
        int itemId,
        CosmeticSource source,
        CancellationToken ct
    ) => await db.Database.ExecuteSqlAsync(
        $"""
         INSERT INTO "InventoryItems" ("UserId", "ItemId", "Source", "GrantedAt")
         VALUES ({userId}, {itemId}, {source.ToString()}, {DateTimeOffset.UtcNow})
         ON CONFLICT ("UserId", "ItemId") DO NOTHING
         """,
        ct
    )
         > 0;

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
    private static Task SyncSupporterAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var source = nameof(CosmeticSource.Donator);

        return db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "InventoryItems" ("UserId", "ItemId", "Source", "GrantedAt")
             SELECT {userId}, "Id", {source}, {DateTimeOffset.UtcNow} FROM "CosmeticItems"
             WHERE "Source" = {source} AND "Enabled"
             ON CONFLICT ("UserId", "ItemId") DO NOTHING
             """,
            ct
        );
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
        if (await db.CosmeticAccounts.AnyAsync(a => a.UserId == userId && a.Supporter, ct))
            await SyncSupporterAsync(db, userId, ct);

        var owned = await db.InventoryItems.AsNoTracking()
            .Where(e => e.UserId == userId)
            .OrderBy(e => e.ItemId)
            .Select(e => e.Item)
            .ToListAsync(ct);

        return owned.Select(item => item.ToItem()).ToArray();
    }

    public static async Task<InventoryResponse> ResponseAsync(ArchiveDbContext db, int userId, CancellationToken ct)
    {
        var account = await AccountAsync(db, userId, ct);

        return new InventoryResponse(
            await OwnedAsync(db, userId, ct),
            account.MadnessPoints,
            account.Supporter,
            account.SupporterCode
        );
    }
}
