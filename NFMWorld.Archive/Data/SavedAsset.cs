using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive.Data;

public sealed class SavedAsset
{
    public const int MaxCategoryLength = 40;

    public int UserId { get; set; }
    public int AssetId { get; set; }
    public Asset Asset { get; set; } = null!;
    public string Category { get; set; } = "";

    internal static Task<Dictionary<int, int>> CountByAssetAsync(ArchiveDbContext db, int[] assetIds, CancellationToken ct)
        => db.SavedAssets.Where(entry => assetIds.Contains(entry.AssetId))
            .GroupBy(entry => entry.AssetId)
            .Select(group => new { AssetId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(entry => entry.AssetId, entry => entry.Count, ct);
}
