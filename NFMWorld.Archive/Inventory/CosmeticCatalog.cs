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
        Rarity = rarity.ToString(),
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
        yield return Item("coat:speed", "Speed Edition Paint", Coat, nameof(PaintCoat.Speed), "", Rare);

        yield return Item("trail:Stars", "Stardust Trail", Trail, nameof(TrailStyle.Stars), "FFD45A,FFF6D5", Uncommon);
        yield return Item("trail:Bubbles", "Bubble Trail", Trail, nameof(TrailStyle.Bubbles), "7FD4FF,E8FAFF", Uncommon);
        yield return Item("trail:Confetti", "Party Trail", Trail, nameof(TrailStyle.Confetti), "FF4D6D,3DA5FF", Rare);
        yield return Item("trail:Lightning", "Storm Trail", Trail, nameof(TrailStyle.Lightning), "6FB7FF,FFFFFF", UltraRare);

        yield return Item("wasted:Confetti", "Confetti Wreck", Wasted, nameof(WastedStyle.Confetti), "FF5C8A", Uncommon);
        yield return Item("wasted:ShortCircuit", "Short Circuit Wreck", Wasted, nameof(WastedStyle.ShortCircuit), "48C8FF", Rare);
        yield return Item("wasted:Frozen", "Frozen Wreck", Wasted, nameof(WastedStyle.Frozen), "BFE9FF", Rare);
        yield return Item("wasted:Ascend", "Ascension Wreck", Wasted, nameof(WastedStyle.Ascend), "FFE9A8", UltraRare);

        (string Key, string Name, string Stat, long Threshold, string Item, CosmeticKind Kind, string Value, string Colors,
            ItemRarity Rarity)[] achievements =
        [
            ("nfm1", "Need For Madness?!", "campaign:nfm1", 1, "Madness Checker", Pattern, nameof(FinishPattern.Checker),
                "FFD23F", Rare),
            ("nfm2", "Need For Madness?! TooOo!?", "campaign:nfm2", 1, "TooOo!? Trail", Trail, nameof(TrailStyle.Lightning),
                "FFD23F,FF4D2E", Rare),
            ("nfm1-starters", "Humble Garage", "goal:nfm1_starters", 1, "Starter Stripes", Pattern, nameof(FinishPattern.Stripes),
                "4FA3FF", Rare),
            ("nfm2-starters", "Humble Garage TooOo!?", "goal:nfm2_starters", 1, "Starter Diagonals", Pattern, nameof(
                FinishPattern.DiagonalStripes
            ), "4FA3FF", Rare),
            ("nfm1-pacifist", "Pacifist", "goal:nfm1_pacifist", 1, "Dove Dust", DustColor, "", "F4F7FF", Rare),
            ("nfm2-pacifist", "Pacifist TooOo!?", "goal:nfm2_pacifist", 1, "Peaceful Exit", Wasted, nameof(WastedStyle.Ascend),
                "DFF3FF", UltraRare),
            ("nfm1-nimi", "Mini Nimi", "goal:nfm1_nimi", 1, "Mini Dots", Pattern, nameof(FinishPattern.Dots), "FFE14A", Rare),
            ("nfm2-nimi", "Mini Nimi TooOo!?", "goal:nfm2_nimi", 1, "Mini Bubbles", Trail, nameof(TrailStyle.Bubbles),
                "FFE14A,FFF7C2", UltraRare),
            ("rough-party", "The Rough Party", "goal:rough_party", 1, "Rough Party Wreck", Wasted, nameof(WastedStyle.Confetti),
                "B24DFF", Rare),
            ("nine-laps", "9/5", "goal:nine_laps", 1, "Overtime Rubber", SkidMarks, "", "2F6BFF", Uncommon),
            ("nifty-7", "Nifty 7", "goal:nifty_7", 1, "Nifty Carbon", Pattern, nameof(FinishPattern.CarbonFiber), "E23B3B",
                UltraRare),
            ("twelve", "12 Can't Pull Me Over", "goal:twelve", 1, "Siren Trail", Trail, nameof(TrailStyle.Lightning),
                "FF2A3A,2A5BFF", UltraRare),
            ("stretch-nimi", "Stretch The Nimi", "goal:stretch_nimi", 1, "Stretched Stripes", Pattern, nameof(
                FinishPattern.Stripes
            ), "FFE14A", Rare),
            ("king", "It's good to be the king!", "goal:king", 1, "Royal Hexagons", Pattern, nameof(FinishPattern.Hexagons),
                "F2C230", Rare),
            ("digger", "CAN YOU DIG IT?!", "goal:digger", 1, "Dug-Up Dust", DustColor, "", "B0793C", Rare),
            ("4d-nightmare", "Four Dimensional Nightmare", "goal:4d_nightmare", 1, "Fourth Dimension", ThreeStopGradient, "",
                "7A2BFF,00E0FF,14002E", UltraRare),
            ("super-star", "You're a super star!!!!", "feat:SuperStar", 1, "Super Stars", Pattern, nameof(FinishPattern.Stars),
                "FFFFFF", Uncommon),
            ("super-star-repeat", "Who are you again?!", "goal:super_star_repeat", 1, "Superstar Trail", Trail, nameof(
                TrailStyle.Stars
            ), "FFFFFF,FFD23F", Rare),
            ("dead-man-driving", "Dead Man Driving", "goal:dead_man_driving", 1, "Smouldering Dust", DustColor, "", "3A3A40",
                Rare),
            ("close-fix", "That Was Close", "feat:CloseFix", 1, "Electric Escape", Wasted, nameof(WastedStyle.ShortCircuit),
                "7CFF6B", Uncommon),
            ("revived", "Back to Action", "goal:revived", 1, "Second Wind Rubber", SkidMarks, "", "35D07F", Uncommon),
            ("final-kill", "Round Winning Kill", "goal:final_kill", 1, "Final Blow", Wasted, nameof(WastedStyle.Explosion),
                "FF3B3B", Uncommon),
            ("multikill", "Multi-kill", "goal:multikill_4", 1, "Warpaint Flames", Pattern, nameof(FinishPattern.Flames), "FF3B1F",
                Rare),
            ("multikill-6", "Bay Harbor Waster", "goal:multikill_6", 1, "Harbor Splatter", Pattern, nameof(FinishPattern.Voronoi),
                "8E1020", UltraRare),
            ("c-beast", "C-Beast", "goal:c_beast", 1, "Beast Camo", Pattern, nameof(FinishPattern.Camo), "C4552B", Rare),
            ("assassination", "Assassination", "feat:Assassination", 1, "Cold-Blooded Wreck", Wasted, nameof(WastedStyle.Frozen),
                "C04BFF", Rare),
            ("power-streak", "POWER, POWER, POWER", "feat:PowerStreak", 1, "Power Surge", Pattern, nameof(FinishPattern.Anodized),
                "FFB000", Rare),
            ("launch", "Sent to 4DV", "feat:Launch", 1, "Vertigo Voronoi", Pattern, nameof(FinishPattern.Voronoi), "4B7DFF",
                Rare),
            ("bounce-chain", "Master of Aerial Bouncing", "feat:BounceChain", 1, "Bouncy Bubbles", Trail, nameof(
                TrailStyle.Bubbles
            ), "FF8AD8,FFE3F6", UltraRare),
            ("first-win", "Humble Beginnings", "wins", 1, "First Win Dots", Pattern, nameof(FinishPattern.Dots), "7FD46B",
                Common),
            ("wins-100", "Centurion", "wins", 100, "Centurion Glitter", Pattern, nameof(FinishPattern.Glitter), "F2C230",
                UltraRare),
            ("explosion", "Casco Won't Cover This", "won_wasting", 100, "Explosive Exit", Wasted, nameof(WastedStyle.Explosion),
                "FF7A18", Rare),
            ("skid-red", "Checkered Past", "won_racing", 100, "Redline Rubber", SkidMarks, "", "A3122A", Rare),
            ("tinted-fire", "Scrapper", "kills", 50, "Cold Fire", Wasted, nameof(WastedStyle.TintedFire), "40A0FF", Uncommon),
            ("waste-100", "Wrecker", "kills", 100, "Violet Fire", Wasted, nameof(WastedStyle.TintedFire), "A64DFF", Uncommon),
            ("toxic-fire", "Demolisher", "kills", 500, "Toxic Fire", Wasted, nameof(WastedStyle.TintedFire), "6BE83A", Rare),
            ("waste-1000", "Scrapyard Legend", "kills", 1000, "Ghost Fire", Wasted, nameof(WastedStyle.TintedFire), "F2F6FF",
                UltraRare),
            ("checkpoints-100", "Getting Around", "checkpoints", 100, "Chalk Rubber", SkidMarks, "", "D8D8D8", Common),
            ("skid-black", "Regular Commute", "checkpoints", 500, "Burnt Rubber", SkidMarks, "", "1E1E1E", Common),
            ("checkpoints-1000", "Long Hauler", "checkpoints", 1000, "Long Haul Dust", DustColor, "", "FF9A3D", Uncommon),
            ("time-confusion", "Confusion in an Illusion", "goal:time_confusion", 1, "Illusion Fade", ThreeStopGradient, "",
                "FF3FA4,FFC53F,4B1FFF", Rare),
            ("time-stretch", "The Stretch", "goal:time_stretch", 1, "Sunset Stretch", ThreeStopGradient, "",
                "FF8A3D,FF2E63,FFE08A", Rare),
            ("time-gunrun", "The Gun Run", "goal:time_gunrun", 1, "Gunmetal Carbon", Pattern, nameof(FinishPattern.CarbonFiber),
                "5B6470", Rare),
            ("time-monsters", "Dances with Monsters", "goal:time_monsters", 1, "Monster Camo", Pattern, nameof(
                FinishPattern
                    .Camo
            ), "7B2BD9", Rare),
            ("time-4dv", "Four Dimensional Vertigo", "goal:time_4dv", 1, "Vertigo Cel Shade", Pattern, nameof(
                FinishPattern.CelShaded
            ), "00B8D9", UltraRare),
            ("overkill", "Overkill", "goal:overkill", 1, "Overkill Outline", OutlineColor, "", "FF2A3A", Rare)
        ];

        foreach (var a in achievements)
        {
            var item = Item("achievement:" + a.Key, a.Item, a.Kind, a.Value, a.Colors, a.Rarity, CosmeticSource.Achievement);
            item.AchievementName = a.Name;
            item.AchievementStat = a.Stat;
            item.AchievementThreshold = a.Threshold;

            yield return item;
        }

        var stonecold = Item("campaign:stonecold", "Stonecold", Stonecold, "", "", UltraRare, CosmeticSource.Campaign);
        stonecold.CampaignKey = CampaignRewards.Both;

        yield return stonecold;

        (string Car, string Name)[] nfm1Skins =
        [
            ("2000tornados", "Tornado Shark"), ("formula7", "Formula 7"), ("canyenaro", "Wow Caninaro"),
            ("lescrab", "La Vita Crab"), ("nimi", "Nimi"), ("maxrevenge", "MAX Revenge"), ("leadoxide", "Lead Oxide"),
            ("king", "EL KING"), ("radicalone", "Radical One"), ("drmonster", "DR Monstaa")
        ];

        foreach (var (car, name) in nfm1Skins)
        {
            var skin = Item(
                "campaign:nfm1:skin:" + car,
                "NFM 1 " + name,
                Skin,
                CosmeticEntitlements.SkinValue("nfmm/" + car, "NFM 1"),
                "",
                Rare,
                CosmeticSource.Campaign
            );
            skin.CampaignKey = CampaignRewards.Nfm1;

            yield return skin;
        }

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
}
