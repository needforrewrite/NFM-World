using System.Text;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Util;

namespace NFMWorld.Archive.Pages;

/// <summary>A dropdown choice. <paramref name="Group"/> is the kind it belongs to, or a stat category.</summary>
public sealed record FormOption(string Group, string Value, string Label);

/// <summary>What the item form's dropdowns offer.</summary>
public sealed record CosmeticFormOptions(
    IReadOnlyList<CosmeticRarity> Rarities,
    IReadOnlyList<FormOption> Values,
    IReadOnlyList<FormOption> Stats,
    IReadOnlyList<FormOption> Campaigns,
    /// <summary>Cars to preview on: the game id or archive id as the group, the content hash as the value.</summary>
    IReadOnlyList<FormOption> Cars,
    string? PreviewFrame,
    string ArchiveUrl
)
{
    public const string ViewDataKey = "CosmeticOptions";

    public static async Task<CosmeticFormOptions> LoadAsync(ArchiveDbContext db, ArchiveOptions options, CancellationToken ct)
    {
        var values = new List<FormOption>();

        var cars = await db.StockAssets.AsNoTracking()
            .Where(a => a.Type == AssetType.Car && a.IsListed && a.IsShipped && a.IsCurrentVersion)
            .OrderBy(a => a.Name)
            .Select(a => new { a.GameId, a.ContentHash, a.Name })
            .ToListAsync(ct);
        var carOptions = cars.DistinctBy(c => c.GameId)
            .Select(c => new FormOption(c.GameId, c.ContentHash, c.Name))
            .ToList();
        var uploadedCars = await db.Assets.AsNoTracking()
            .Where(a => a.Type == AssetType.Car
                        && a.IsValidated
                        && !a.IsTakedown
                        && (a.ReviewStatus == AssetReviewStatus.Verified || a.ReviewStatus == AssetReviewStatus.Legacy)
            )
            .OrderBy(a => a.Name)
            .Select(a => new { a.ContentHash, a.Name })
            .ToListAsync(ct);
        carOptions.AddRange(
            uploadedCars.Select(c => new FormOption("archive/" + c.ContentHash, c.ContentHash, c.Name))
        );

        AddNames(values, CosmeticKind.Pattern, FinishPattern.None);
        AddNames(values, CosmeticKind.Coat, PaintCoat.Standard, PaintCoat.Shiny);
        AddNames(values, CosmeticKind.Trail, TrailStyle.None, TrailStyle.Ribbon);
        AddNames(values, CosmeticKind.Wasted, WastedStyle.Fire);

        var wheels = await db.Assets.AsNoTracking()
            .Where(a => a.Type == AssetType.Wheel && a.IsValidated && !a.IsTakedown)
            .OrderBy(a => a.Name)
            .Select(a => new { a.Name, a.ContentHash, Owner = a.Owner != null ? a.Owner.Username : null })
            .ToListAsync(ct);
        values.AddRange(
            wheels.Select(
                w => new FormOption(
                    nameof(CosmeticKind.Wheel),
                    "archive/" + w.ContentHash,
                    $"{w.Name} by {w.Owner ?? "unknown"}"
                )
            )
        );
        values.AddRange(BundledSkins());

        var skins = await db.Assets.AsNoTracking()
            .Where(a => a.Type == AssetType.Skin && a.IsValidated && !a.IsTakedown)
            .OrderBy(a => a.Name)
            .Select(a => new { a.Name, a.ContentHash, Owner = a.Owner != null ? a.Owner.Username : null })
            .ToListAsync(ct);
        values.AddRange(
            from skin in skins
            from car in carOptions
            select new FormOption(
                nameof(CosmeticKind.Skin),
                CosmeticEntitlements.SkinValue(car.Group, "archive/" + skin.ContentHash),
                $"{skin.Name} by {skin.Owner ?? "unknown"} on {car.Label}"
            )
        );

        var stats = AchievementStats.Totals.Select(t => new FormOption("Totals", t.Key, t.Label))
            .Concat(AchievementStats.Goals.Select(g => new FormOption("Once", g.Key, g.Label)))
            .ToList();
        var keys = await db.UserStats.AsNoTracking()
            .Where(s => s.Key.StartsWith("wastes:car:")
                        || s.Key.StartsWith("checkpoints:car:")
                        || s.Key.StartsWith("stage_played:")
                        || s.Key.StartsWith("stage_wins:")
            )
            .Select(s => s.Key)
            .Distinct()
            .OrderBy(k => k)
            .ToListAsync(ct);

        foreach (var (prefix, label) in AchievementStats.Targeted)
            stats.AddRange(
                keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(k => new FormOption(label, k, $"{label} {k[prefix.Length..]}"))
            );

        return new CosmeticFormOptions(
            await db.CosmeticRarities.AsNoTracking().OrderBy(r => r.SortOrder).ThenBy(r => r.Name).ToListAsync(ct),
            values,
            stats,
            [
                new FormOption("", CampaignRewards.Nfm1, "NFM 1 (one item per completion)"),
                new FormOption("", CampaignRewards.Nfm2, "NFM 2"),
                new FormOption("", CampaignRewards.Both, "Both campaigns beaten")
            ],
            carOptions,
            AssetPreview.CosmeticFrame(options),
            options.PublicBaseUrl
        );
    }

    private static void AddNames<T>(List<FormOption> values, CosmeticKind kind, params T[] excluded)
        where T : struct, Enum
        => values.AddRange(
            Enum.GetValues<T>()
                .Where(v => !excluded.Contains(v))
                .Select(v => new FormOption(kind.ToString(), v.ToString(), Words(v.ToString())))
        );

    /// <summary>"DiagonalStripes" to "Diagonal stripes".</summary>
    public static string Words(string name)
    {
        var text = new StringBuilder(name.Length + 4);

        foreach (var c in name)
        {
            if (char.IsUpper(c) && text.Length > 0)
                text.Append(' ').Append(char.ToLowerInvariant(c));
            else
                text.Append(c);
        }

        return text.ToString();
    }

    private static string ModelFolder => Path.Combine(AppContext.BaseDirectory, "data", "models");

    private static string CarFolder => Path.Combine(ModelFolder, "nfmm", "cars");

    /// <summary>The file of a skin that a bundled car declares, or null.</summary>
    public static string? SkinFile(string carId, string skin)
    {
        const string collection = "nfmm/";

        // Matched against the folder's own names, so the request never becomes part of a path.
        if (!carId.StartsWith(collection, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(CarFolder))
            return null;

        var car = Directory.EnumerateFiles(CarFolder, "*.rad").FirstOrDefault(file => string.Equals(
                Path.GetFileNameWithoutExtension(file),
                carId[collection.Length..],
                StringComparison.OrdinalIgnoreCase
            )
        );

        if (car is null)
            return null;

        foreach (var (name, path) in CarSkins.ParseDeclarations(File.ReadAllText(car)))
            if (name == skin && Path.Combine(ModelFolder, path) is var file && File.Exists(file))
                return file;

        return null;
    }

    private static IEnumerable<FormOption> BundledSkins()
    {
        var folder = CarFolder;

        if (!Directory.Exists(folder))
            yield break;

        foreach (var file in Directory.EnumerateFiles(folder, "*.rad").Order(StringComparer.OrdinalIgnoreCase))
        {
            var car = Path.GetFileNameWithoutExtension(file);

            foreach (var (name, _) in CarSkins.ParseDeclarations(File.ReadAllText(file)))
                yield return new FormOption(
                    nameof(CosmeticKind.Skin),
                    CosmeticEntitlements.SkinValue("nfmm/" + car, name),
                    $"{car}: {name}"
                );
        }
    }
}
