using System.Globalization;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Data;

/// <summary>How an item is obtained. Stored by name.</summary>
public enum CosmeticSource
{
    Donator,
    Achievement,
    Campaign,
    Drop,
    Event,
    AdminGrant,
    Dev
}

public sealed class CosmeticRarity
{
    public required string Id { get; set; }
    public string Name { get; set; } = "";
    public int Color { get; set; }
    public int SortOrder { get; set; }
    public int Weight { get; set; }
    public int Price { get; set; }
    public int DuplicatePoints { get; set; }
}

public sealed class CosmeticDefinition
{
    public int Id { get; set; }

    /// <summary>Set on seeded rows only, so seeding never adds them twice or touches admin edits.</summary>
    public string? SeedKey { get; set; }

    public required string Name { get; set; }
    public CosmeticKind Kind { get; set; }
    public string Value { get; set; } = "";

    /// <summary>Comma-separated <c>RRGGBB</c> locked colours.</summary>
    public string Colors { get; set; } = "";

    public bool Dyeable { get; set; }
    public string Rarity { get; set; } = "Common";
    public CosmeticSource Source { get; set; }
    public string? AchievementStat { get; set; }

    /// <summary>What the achievement is called, apart from the item it gives.</summary>
    public string? AchievementName { get; set; }
    public long AchievementThreshold { get; set; }
    public string? CampaignKey { get; set; }
    public long? EventStartsAtUnixMs { get; set; }
    public long? EventEndsAtUnixMs { get; set; }
    public bool Enabled { get; set; } = true;

    public int[] ColorValues() => Colors.Length == 0
        ? []
        : Array.ConvertAll(Colors.Split(','), c => int.Parse(c, NumberStyles.HexNumber, CultureInfo.InvariantCulture));

    public CosmeticItem ToItem(IReadOnlyDictionary<string, CosmeticRarity> rarities)
    {
        var tier = rarities[Rarity];
        // Older clients only understand the original four enum values.
        var legacy = Enum.TryParse<ItemRarity>(Rarity, out var value) ? value : ItemRarity.Common;

        return new CosmeticItem(Id, Name, Kind, Value, ColorValues(), Dyeable, legacy)
        {
            Tier = new RarityInfo(tier.Name, tier.Color, tier.SortOrder)
        };
    }
}

public sealed class InventoryEntry
{
    public int UserId { get; set; }
    public int ItemId { get; set; }
    public CosmeticDefinition Item { get; set; } = null!;
    public CosmeticSource Source { get; set; }
    public DateTimeOffset GrantedAt { get; set; }

    /// <summary>The owner has opened their inventory since getting it.</summary>
    public bool Seen { get; set; }
}

/// <summary>A user's points balance and supporter state.</summary>
public sealed class CosmeticAccount
{
    public int UserId { get; set; }
    public int MadnessPoints { get; set; }
    public bool Supporter { get; set; }
    public required string SupporterCode { get; set; }
}

public sealed class UserStat
{
    public int UserId { get; set; }
    public required string Key { get; set; }
    public long Value { get; set; }
}

public sealed class Donation
{
    public int Id { get; set; }
    public required string TransactionId { get; set; }

    /// <summary>Null until matched to an account, automatically or by an admin.</summary>
    public int? UserId { get; set; }

    public string FromName { get; set; } = "";
    public string? Message { get; set; }
    public string? Amount { get; set; }
    public string? Currency { get; set; }
    public string? Type { get; set; }
    public string? DiscordUserId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class DropLog
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public required string MatchKey { get; set; }
    public int ItemId { get; set; }
    public bool Duplicate { get; set; }
    public int Points { get; set; }
    public long GrantedAtUnixMs { get; set; }
}
