using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Util;
using static NFMWorldLibrary.Cosmetics.CosmeticKind;
using static NFMWorldLibrary.Cosmetics.ItemRarity;

namespace NFMWorld.Archive.Inventory;

/// <summary>The default items. Seeding only adds rows that are missing.</summary>
public static class CosmeticCatalog
{
    public static async Task SeedAsync(ArchiveDbContext db, CancellationToken ct)
    {
        var existing = (await db.CosmeticItems.Where(i => i.SeedKey != null).Select(i => i.SeedKey!).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var missing = Defaults().Where(i => !existing.Contains(i.SeedKey!)).ToList();

        if (missing.Count == 0)
            return;

        db.CosmeticItems.AddRange(missing);
        await db.SaveChangesAsync(ct);
    }

    private static CosmeticDefinition Item(
        string key,
        string name,
        CosmeticKind kind,
        string value,
        string colors,
        ItemRarity rarity,
        CosmeticSource source = CosmeticSource.Drop,
        bool dyeable = false
    ) => new()
    {
        SeedKey = key,
        Name = name,
        Kind = kind,
        Value = value,
        Colors = colors,
        Rarity = rarity,
        Source = source,
        Dyeable = dyeable
    };

    private static IEnumerable<CosmeticDefinition> Defaults()
    {
        // Each pattern comes in graphite, ivory and one signature ink.
        (FinishPattern Pattern, string Name, string Signature, string Hex, ItemRarity Rarity)[] patterns =
        [
            (FinishPattern.Checker, "Checker", "Crimson", "B3122E", Rare),
            (FinishPattern.Stripes, "Stripes", "Racing Gold", "D4AF37", Rare),
            (FinishPattern.DiagonalStripes, "Diagonal Stripes", "Signal Orange", "FF7A18", Rare),
            (FinishPattern.Dots, "Dots", "Bubblegum", "F06BA8", Rare),
            (FinishPattern.Stars, "Stars", "Gold", "E8C14A", Rare),
            (FinishPattern.Hexagons, "Hexagons", "Electric Blue", "1E90FF", Rare),
            (FinishPattern.Camo, "Camo", "Olive", "55652F", Rare),
            (FinishPattern.Flames, "Flames", "Blue Flame", "2E7BFF", UltraRare),
            (FinishPattern.Glitter, "Glitter", "Rose Gold", "E0A899", UltraRare),
            (FinishPattern.Voronoi, "Voronoi", "Emerald", "0F8F5F", Rare),
            (FinishPattern.Anodized, "Anodized", "Violet", "6A35C2", UltraRare),
            (FinishPattern.CelShaded, "Cel Shade", "Cobalt", "2447A8", Rare),
            (FinishPattern.CarbonFiber, "Carbon Fiber", "Titanium", "8C929B", Rare)
        ];

        foreach (var p in patterns)
        {
            var value = p.Pattern.ToString();

            yield return Item($"pattern:{value}:graphite", $"Graphite {p.Name}", Pattern, value, "1C1C20", Common);
            yield return Item($"pattern:{value}:ivory", $"Ivory {p.Name}", Pattern, value, "F2EBDC", Uncommon);
            yield return Item($"pattern:{value}:signature", $"{p.Signature} {p.Name}", Pattern, value, p.Hex, p.Rarity);
        }

        yield return Item("coat:flake", "Metal Flake", Coat, nameof(PaintCoat.Flake), "", Rare);

        yield return Item("trail:Stars", "Stardust Trail", Trail, nameof(TrailStyle.Stars), "FFD45A,FFF6D5", Uncommon);
        yield return Item("trail:Bubbles", "Bubble Trail", Trail, nameof(TrailStyle.Bubbles), "7FD4FF,E8FAFF", Uncommon);
        yield return Item("trail:Confetti", "Party Trail", Trail, nameof(TrailStyle.Confetti), "FF4D6D,3DA5FF", Rare);
        yield return Item("trail:Lightning", "Storm Trail", Trail, nameof(TrailStyle.Lightning), "6FB7FF,FFFFFF", UltraRare);

        yield return Item("wasted:Confetti", "Confetti Wreck", Wasted, nameof(WastedStyle.Confetti), "FF5C8A", Uncommon);
        yield return Item("wasted:ShortCircuit", "Short Circuit Wreck", Wasted, nameof(WastedStyle.ShortCircuit), "48C8FF", Rare);
        yield return Item("wasted:Frozen", "Frozen Wreck", Wasted, nameof(WastedStyle.Frozen), "BFE9FF", Rare);
        yield return Item("wasted:Ascend", "Ascension Wreck", Wasted, nameof(WastedStyle.Ascend), "FFE9A8", UltraRare);

        yield return Achievement(
            Item("achievement:tinted-fire", "Cold Fire", Wasted, nameof(WastedStyle.TintedFire), "40A0FF", Uncommon),
            "kills",
            50
        );
        yield return Achievement(
            Item("achievement:toxic-fire", "Toxic Fire", Wasted, nameof(WastedStyle.TintedFire), "6BE83A", Rare),
            "kills",
            250
        );
        yield return Achievement(
            Item("achievement:explosion", "Explosive Exit", Wasted, nameof(WastedStyle.Explosion), "FF7A18", Rare),
            "wasting_wins",
            10
        );
        yield return Achievement(
            Item("achievement:skid-black", "Burnt Rubber", SkidMarks, "", "1E1E1E", Common),
            "checkpoints",
            500
        );
        yield return Achievement(
            Item("achievement:skid-red", "Redline Rubber", SkidMarks, "", "A3122A", Rare),
            "race_wins",
            25
        );

        var stonecold = Item("campaign:stonecold", "Stonecold", Stonecold, "", "", UltraRare, CosmeticSource.Campaign);
        stonecold.CampaignKey = CampaignRewards.Both;

        yield return stonecold;

        yield return Item(
            "dev:trail",
            "Played with a Dev",
            Trail,
            nameof(TrailStyle.Stars),
            "00FFC3,FF2E88",
            UltraRare,
            CosmeticSource.Dev
        );

        yield return Item("donator:outline", "Custom Outline", OutlineColor, "", "FFFFFF", Rare, CosmeticSource.Donator, true);
        yield return Item(
            "donator:outline-gradient",
            "Custom Outline Gradient",
            OutlineGradient,
            "",
            "FF2E88,2E7BFF",
            Rare,
            CosmeticSource.Donator,
            true
        );
        yield return Item(
            "donator:three-stop",
            "Three-Stop Gradient",
            ThreeStopGradient,
            "",
            "FF7A18,6A35C2",
            Rare,
            CosmeticSource.Donator,
            true
        );
        yield return Item(
            "donator:rainbow",
            "Rainbow Trail",
            Trail,
            nameof(TrailStyle.Rainbow),
            "FF0000,0000FF",
            Rare,
            CosmeticSource.Donator,
            true
        );
        yield return Item("donator:dust", "Custom Dust", DustColor, "", "C8A2FF", Rare, CosmeticSource.Donator, true);
    }

    private static CosmeticDefinition Achievement(CosmeticDefinition item, string stat, long threshold)
    {
        item.Source = CosmeticSource.Achievement;
        item.AchievementStat = stat;
        item.AchievementThreshold = threshold;

        return item;
    }
}
