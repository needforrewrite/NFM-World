using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Inventory;

/// <summary>Grant rules for campaign completions. Nothing calls this until campaigns exist.</summary>
public static class CampaignRewards
{
    public const string Nfm1 = "nfm1";
    public const string Nfm2 = "nfm2";
    public const string Both = "nfm1+nfm2";

    internal static async Task CompleteAsync(ArchiveDbContext db, int userId, string campaign, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MatchRewards.AddStatAsync(db, userId, "campaign:" + campaign, 1, ct);

        var completed = await db.UserStats.CountAsync(
            s => s.UserId == userId && (s.Key == "campaign:" + Nfm1 || s.Key == "campaign:" + Nfm2) && s.Value > 0,
            ct
        );

        if (completed == 2)
        {
            var unlocked = false;
            var rewards = await db.CosmeticItems
                .Where(i => i.Enabled && i.Source == CosmeticSource.Campaign && i.CampaignKey == Both)
                .Select(i => i.Id)
                .ToListAsync(ct);

            foreach (var id in rewards)
                unlocked |= await CosmeticInventory.GrantAsync(db, userId, id, CosmeticSource.Campaign, ct);

            // Every nfm1 completion after the unlock drops one more NFM1 item.
            if (!unlocked && campaign == Nfm1)
            {
                var pool = await db.CosmeticItems
                    .Where(i => i.Enabled
                                && i.Source == CosmeticSource.Campaign
                                && i.CampaignKey == Nfm1
                                && !db.InventoryItems.Any(e => e.UserId == userId && e.ItemId == i.Id)
                    )
                    .Select(i => i.Id)
                    .ToListAsync(ct);

                if (pool.Count > 0)
                    await CosmeticInventory.GrantAsync(
                        db,
                        userId,
                        pool[Random.Shared.Next(pool.Count)],
                        CosmeticSource.Campaign,
                        ct
                    );
            }
        }

        await transaction.CommitAsync(ct);
    }
}
