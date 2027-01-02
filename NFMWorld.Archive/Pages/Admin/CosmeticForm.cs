using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Archive.Pages;

/// <summary>The fields of an item as the admin pages post them.</summary>
public sealed class CosmeticForm
{
    public string? Name { get; set; }
    public CosmeticKind Kind { get; set; }
    public string? Value { get; set; }
    public string? Color1 { get; set; } = "#ffffff";
    public string? Color2 { get; set; } = "#000000";
    public string? StartColor { get; set; } = "#ff2e88";

    /// <summary>A three-stop gradient that also sets the first stop, instead of using the paint colour.</summary>
    public bool LockStart { get; set; }

    public bool Dyeable { get; set; }
    public string Rarity { get; set; } = "Common";
    public CosmeticSource Source { get; set; } = CosmeticSource.Drop;
    public string? AchievementStat { get; set; }
    public string? AchievementName { get; set; }
    public long AchievementThreshold { get; set; }
    public string? CampaignKey { get; set; }

    /// <summary>Both are UTC.</summary>
    public DateTime? EventStart { get; set; }

    public DateTime? EventEnd { get; set; }
    public bool Enabled { get; set; } = true;

    private static int ColorCount(CosmeticKind kind) => kind switch
    {
        CosmeticKind.ThreeStopGradient or CosmeticKind.OutlineGradient or CosmeticKind.Trail => 2,
        CosmeticKind.Pattern or CosmeticKind.OutlineColor or CosmeticKind.SkidMarks or CosmeticKind.DustColor
            or CosmeticKind.Wasted => 1,
        _ => 0
    };

    public static CosmeticForm From(CosmeticDefinition item)
    {
        var colors = item.Colors.Split(',', StringSplitOptions.RemoveEmptyEntries);

        return new CosmeticForm
        {
            Name = item.Name,
            Kind = item.Kind,
            Value = item.Value,
            Color1 = colors.Length > 0 ? "#" + colors[0].ToLowerInvariant() : "#ffffff",
            Color2 = colors.Length > 1 ? "#" + colors[1].ToLowerInvariant() : "#000000",
            StartColor = colors.Length > 2 ? "#" + colors[2].ToLowerInvariant() : "#ff2e88",
            LockStart = item.Kind == CosmeticKind.ThreeStopGradient && colors.Length > 2,
            Dyeable = item.Dyeable,
            Rarity = item.Rarity,
            Source = item.Source,
            AchievementStat = item.AchievementStat,
            AchievementName = item.AchievementName,
            AchievementThreshold = item.AchievementThreshold,
            CampaignKey = item.CampaignKey,
            EventStart = Time(item.EventStartsAtUnixMs),
            EventEnd = Time(item.EventEndsAtUnixMs),
            Enabled = item.Enabled
        };
    }

    private static DateTime? Time(long? unixMs)
        => unixMs is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime : null;

    private static long Unix(DateTime time)
        => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    /// <summary>Writes the form onto <paramref name="item"/>, or returns why it cannot be saved.</summary>
    public async Task<string?> ApplyAsync(CosmeticDefinition item, ArchiveDbContext db, CancellationToken ct)
    {
        var name = Name?.Trim() ?? "";

        if (name.Length is 0 or > 80)
            return "Enter a name of 1-80 characters.";
        if (!Enum.IsDefined(Kind)
            || !Enum.IsDefined(Source)
            || !await db.CosmeticRarities.AnyAsync(r => r.Id == Rarity, ct))
            return "Unknown kind, rarity or source.";

        var value = Value?.Trim() ?? "";

        switch (Kind)
        {
            case CosmeticKind.Pattern:

                if (!IsName(value, FinishPattern.None))
                    return "The value must be a pattern name.";

                break;
            case CosmeticKind.Coat:

                if (!IsName(value, PaintCoat.Standard, PaintCoat.Shiny))
                    return "The value must be a coat other than Standard or Shiny.";

                break;
            case CosmeticKind.Trail:

                if (!IsName(value, TrailStyle.None, TrailStyle.Ribbon))
                    return "The value must be a trail name other than None or Ribbon.";

                break;
            case CosmeticKind.Wasted:

                if (!IsName(value, WastedStyle.Fire))
                    return "The value must be a wreck effect other than Fire.";

                break;
            case CosmeticKind.Wheel:
                var hash = value.StartsWith("archive/", StringComparison.Ordinal) ? value["archive/".Length..] : "";

                if (!await db.Assets.AnyAsync(
                    a => a.ContentHash == hash && a.Type == AssetType.Wheel && a.IsValidated && !a.IsTakedown,
                    ct
                ))
                    return "The value must be archive/<hash> of a validated wheel upload.";

                break;
            case CosmeticKind.Skin:
                var parts = value.Split('|');

                if (parts.Length != 2)
                    return "The value must be carId|skinName or carId|archive/<hash>.";

                var carId = parts[0].Trim();
                var skinId = parts[1].Trim();

                if (carId.Length == 0 || skinId.Length == 0)
                    return "The value must be carId|skinName or carId|archive/<hash>.";

                if (skinId.StartsWith(RadpackReader.ArchivePrefix, StringComparison.Ordinal))
                {
                    if (!RadpackReader.IsArchiveId(skinId))
                        return "The value must be carId|archive/<hash> of a validated skin upload.";

                    skinId = RadpackReader.Identity(skinId);
                    var skinHash = skinId[RadpackReader.ArchivePrefix.Length..];

                    if (!await db.Assets.AnyAsync(
                        a => a.ContentHash == skinHash && a.Type == AssetType.Skin && a.IsValidated && !a.IsTakedown,
                        ct
                    ))
                        return "The value must be carId|archive/<hash> of a validated skin upload.";

                    var normalizedCar = carId.ToLowerInvariant();
                    var carHash = RadpackReader.IsArchiveId(normalizedCar)
                        ? RadpackReader.Identity(normalizedCar)[RadpackReader.ArchivePrefix.Length..]
                        : null;
                    var knownCar = carHash is not null
                        ? await db.Assets.AnyAsync(
                            a => a.ContentHash == carHash
                                 && a.Type == AssetType.Car
                                 && a.IsValidated
                                 && !a.IsTakedown
                                 && (a.ReviewStatus == AssetReviewStatus.Verified
                                     || a.ReviewStatus == AssetReviewStatus.Legacy),
                            ct
                        )
                        : await db.StockAssets.AnyAsync(
                            a => a.Type == AssetType.Car
                                 && a.IsListed
                                 && a.IsShipped
                                 && a.IsCurrentVersion
                                 && a.GameId.ToLower() == normalizedCar,
                            ct
                        );

                    if (!knownCar)
                        return "The car must be a stock car or a validated car upload.";
                }

                value = CosmeticEntitlements.SkinValue(carId, skinId);

                break;
            default:
                value = "";

                break;
        }

        // Stored as middle, end, start: the start is optional.
        string[] colors = [Color1 ?? "", Color2 ?? "", StartColor ?? ""];
        var count = ColorCount(Kind) + (Kind == CosmeticKind.ThreeStopGradient && LockStart ? 1 : 0);

        for (var i = 0; i < count; i++)
        {
            var color = colors[i];

            if (color.Length != 7 || color[0] != '#' || !color.Skip(1).All(char.IsAsciiHexDigit))
                return "Colours must be #rrggbb.";
        }

        if (Source == CosmeticSource.Achievement
            && (string.IsNullOrWhiteSpace(AchievementStat) || AchievementThreshold <= 0))
            return "An achievement needs a stat and a positive threshold.";
        if (AchievementName is { Length: > 80 })
            return "An achievement name can have up to 80 characters.";
        if (Source == CosmeticSource.Campaign && string.IsNullOrWhiteSpace(CampaignKey))
            return "A campaign item needs a campaign key.";
        if (Source == CosmeticSource.Event && (EventStart is null || EventEnd is null || EventEnd <= EventStart))
            return "An event needs a start and a later end.";

        item.Name = name;
        item.Kind = Kind;
        item.Value = value;
        item.Colors = string.Join(',', colors.Take(count).Select(c => c[1..].ToUpperInvariant()));
        item.Dyeable = Dyeable;
        item.Rarity = Rarity;
        item.Source = Source;
        item.AchievementStat = Source == CosmeticSource.Achievement ? AchievementStat!.Trim() : null;
        item.AchievementName = Source == CosmeticSource.Achievement && AchievementName?.Trim() is { Length: > 0 } title
            ? title : null;
        item.AchievementThreshold = Source == CosmeticSource.Achievement ? AchievementThreshold : 0;
        item.CampaignKey = Source == CosmeticSource.Campaign ? CampaignKey!.Trim() : null;
        item.EventStartsAtUnixMs = Source == CosmeticSource.Event ? Unix(EventStart!.Value) : null;
        item.EventEndsAtUnixMs = Source == CosmeticSource.Event ? Unix(EventEnd!.Value) : null;
        item.Enabled = Enabled;

        return null;
    }

    private static bool IsName<T>(string value, params ReadOnlySpan<T> excluded) where T : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<T>())
        {
            if (candidate.ToString() != value)
                continue;

            foreach (var skip in excluded)
                if (EqualityComparer<T>.Default.Equals(skip, candidate))
                    return false;

            return true;
        }

        return false;
    }
}
