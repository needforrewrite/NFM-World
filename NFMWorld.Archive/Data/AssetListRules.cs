using Microsoft.EntityFrameworkCore;

namespace NFMWorld.Archive.Data;

public sealed record PublicListMember(
    int Id,
    string Name,
    string Type,
    string ContentHash,
    long SizeBytes,
    string? Description,
    string? Author,
    string? StockGameId,
    int? LapCount,
    bool DisableSpecialStageProperties
);

/// <summary>
/// Rules shared by the list endpoints and the admin pages, so the two surfaces cannot drift the
/// way the two upload surfaces once did.
/// </summary>
public static class AssetListRules
{
    public const int MaxNameLength = 80;

    /// <summary>A fresh immutable reference. Never derived from the name, which may change.</summary>
    public static string NewPublicId() => Guid.NewGuid().ToString("N");

    /// <summary>Trims and bounds the name; null when it is empty or too long.</summary>
    public static string? NormalizeName(string? name)
    {
        var trimmed = name?.Trim();

        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxNameLength ? null : trimmed;
    }

    /// <summary>Trims the description; over-long text is refused rather than truncated.</summary>
    public static bool TryNormalizeDescription(string? description, out string? normalized)
    {
        normalized = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        return normalized is null || normalized.Length <= AssetUpload.MaxDescriptionLength;
    }

    /// <summary>Parses a list's kind filter; empty or "any" means a mixed list.</summary>
    public static bool TryParseKind(string? text, out AssetType? kind)
    {
        kind = null;

        if (string.IsNullOrWhiteSpace(text) || text.Equals("any", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!Enum.TryParse<AssetType>(text.Trim(), true, out var parsed) || !Enum.IsDefined(parsed))
            return false;

        kind = parsed;

        return true;
    }

    public static IQueryable<AssetListEntry> PublicMembers(this IQueryable<AssetListEntry> entries)
        => entries.Where(entry => (entry.StockAsset != null && entry.StockAsset.IsListed)
                                  || (entry.Asset != null
                                      && entry.Asset.IsPublic
                                      && !entry.Asset.IsTakedown
                                      && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                                          || entry.Asset.ReviewStatus == AssetReviewStatus.Legacy))
        );

    public static IQueryable<StockAsset> SelectableStock(this IQueryable<StockAsset> assets)
        => assets.Where(asset => asset.IsListed
                                 && (asset.Type != AssetType.Stage
                                     || asset.IsShipped && asset.IsCurrentVersion)
        );

    public static IQueryable<AssetListEntry> MatchingAsset(
        this IQueryable<AssetListEntry> entries,
        ArchiveDbContext db,
        int? assetId,
        string? stockHash
    )
    {
        if (stockHash is null)
            return entries.Where(entry => entry.AssetId == assetId && entry.StockHash == null);

        var stageIds = db.StockAssets.Where(asset => asset.Type == AssetType.Stage && asset.ContentHash == stockHash)
            .Select(asset => asset.GameId);

        return entries.Where(entry => entry.StockHash == stockHash
                                      || entry.StockAsset != null
                                      && entry.StockAsset.Type == AssetType.Stage
                                      && stageIds.Contains(entry.StockAsset.GameId)
        );
    }

    public static IQueryable<PublicListMember> DescribePublicMembers(this IQueryable<AssetListEntry> entries)
        => entries.PublicMembers().OrderBy(entry => entry.Position).ThenBy(entry => entry.Id)
            .Select(entry => new PublicListMember(
                    entry.AssetId ?? 0,
                    entry.StockAsset != null ? entry.StockAsset.Name : entry.Asset!.Name,
                    (entry.StockAsset != null ? entry.StockAsset.Type : entry.Asset!.Type).ToString(),
                    entry.StockHash ?? entry.Asset!.ContentHash,
                    entry.StockAsset != null ? entry.StockAsset.SizeBytes : entry.Asset!.SizeBytes,
                    entry.Asset != null ? entry.Asset.Description : null,
                    entry.StockAsset != null ? StockAssetIndex.Author
                    : entry.Asset!.Owner != null && entry.Asset.Owner.DeletedAt == null ? entry.Asset.Owner.Username : null,
                    entry.StockAsset != null ? entry.StockAsset.GameId : null,
                    entry.LapCount,
                    entry.DisableSpecialStageProperties
                )
            );

    public static Task<bool> HasOtherKindAsync(ArchiveDbContext db, int listId, AssetType kind, CancellationToken ct)
        => db.AssetListEntries.AnyAsync(
            entry => entry.ListId == listId
                     && (entry.StockAsset != null ? entry.StockAsset.Type : entry.Asset!.Type)
                     != kind,
            ct
        );

    public static async Task<string?> UpdateStageSettingsAsync(
        ArchiveDbContext db,
        AssetListEntry entry,
        int? lapCount,
        bool disableSpecialStageProperties,
        CancellationToken ct
    )
    {
        if ((entry.StockAsset?.Type ?? entry.Asset?.Type) != AssetType.Stage)
            return "Only stages can have stage settings.";

        if (lapCount is < 1 or > byte.MaxValue)
            return $"Enter a lap count from 1 to {byte.MaxValue}, or leave it blank to use the stage default.";

        entry.LapCount = lapCount;
        entry.DisableSpecialStageProperties = disableSpecialStageProperties;
        entry.List.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        return null;
    }

    public static async Task<string?> AddMemberAsync(
        ArchiveDbContext db,
        AssetList list,
        int? assetId,
        string? stockHash,
        CancellationToken ct
    )
    {
        if ((assetId is null) == (stockHash is null))
            return "Choose one asset to add.";

        AssetType? type;

        if (stockHash is not null)
        {
            var requested = await db.StockAssets.AsNoTracking().FirstOrDefaultAsync(asset => asset.ContentHash == stockHash, ct);
            var selectable = db.StockAssets.SelectableStock();
            var current = requested?.Type == AssetType.Stage
                ? await selectable.FirstOrDefaultAsync(
                    asset => asset.Type == AssetType.Stage && asset.GameId == requested.GameId,
                    ct
                )
                : await selectable.FirstOrDefaultAsync(asset => asset.ContentHash == stockHash, ct);
            type = current?.Type;
            stockHash = current?.ContentHash;
        }
        else
        {
            type = await db.Assets.Listed().Where(asset => asset.Id == assetId)
                .Select(asset => (AssetType?)asset.Type).FirstOrDefaultAsync(ct);
        }

        if (type is null)
            return "Only a publicly listed asset can join a list.";
        if (list.Kind is { } kind && type != kind)
            return $"This list only accepts {kind} assets.";

        var members = db.AssetListEntries.Where(entry => entry.ListId == list.Id);

        if (await members.MatchingAsset(db, assetId, stockHash).AnyAsync(ct))
            return null;

        var position = await members.Select(entry => (int?)entry.Position).MaxAsync(ct) ?? -1;
        db.AssetListEntries.Add(new AssetListEntry
        {
            ListId = list.Id, AssetId = assetId, StockHash = stockHash, Position = position + 1
        });
        list.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        return null;
    }
}
