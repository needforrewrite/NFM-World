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
    IReadOnlyList<FormOption> Values,
    IReadOnlyList<FormOption> Stats,
    IReadOnlyList<FormOption> Campaigns,
    /// <summary>Stock cars to preview on: the game id as the group, the content hash as the value.</summary>
    IReadOnlyList<FormOption> Cars,
    string? PreviewFrame,
    string ArchiveUrl
)
{
    public const string ViewDataKey = "CosmeticOptions";

    private static readonly (string Key, string Label)[] Totals =
    [
        ("games", "Matches played"), ("wins", "Matches won"),
        ("races", "Races played"), ("race_wins", "Races won"),
        ("wasting_games", "Wasting matches"), ("wasting_wins", "Wasting matches won"),
        ("both_games", "Racing + wasting matches"), ("both_wins_racer", "Racing + wasting won by racing"),
        ("both_wins_waster", "Racing + wasting won by wasting"),
        ("outnumbered_waster_wins", "Outnumbered wasting wins"),
        ("kills", "Cars wasted"), ("deaths", "Times wasted"), ("checkpoints", "Checkpoints passed")
    ];

    // Per car and per stage keys exist once someone has played them.
    private static readonly (string Prefix, string Label)[] Targeted =
    [
        ("wastes:car:", "Cars wasted using"), ("checkpoints:car:", "Checkpoints using"),
        ("stage_played:", "Matches on"), ("stage_wins:", "Wins on")
    ];

    public static async Task<CosmeticFormOptions> LoadAsync(ArchiveDbContext db, ArchiveOptions options, CancellationToken ct)
    {
        var values = new List<FormOption>();

        AddNames<FinishPattern>(values, CosmeticKind.Pattern, FinishPattern.None);
        values.Add(new FormOption(nameof(CosmeticKind.Coat), nameof(PaintCoat.Flake), "Flake"));
        AddNames<TrailStyle>(values, CosmeticKind.Trail, TrailStyle.None, TrailStyle.Ribbon);
        AddNames<WastedStyle>(values, CosmeticKind.Wasted, WastedStyle.Fire);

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

        var stats = Totals.Select(t => new FormOption("Totals", t.Key, t.Label)).ToList();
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

        foreach (var (prefix, label) in Targeted)
            stats.AddRange(
                keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(k => new FormOption(label, k, $"{label} {k[prefix.Length..]}"))
            );

        var cars = await db.StockAssets.AsNoTracking()
            .Where(a => a.Type == AssetType.Car && a.IsListed && a.IsShipped && a.IsCurrentVersion)
            .OrderBy(a => a.Name)
            .Select(a => new { a.GameId, a.ContentHash, a.Name })
            .ToListAsync(ct);

        return new CosmeticFormOptions(
            values,
            stats,
            [
                new FormOption("", CampaignRewards.Nfm1, "NFM 1 (one item per completion)"),
                new FormOption("", CampaignRewards.Nfm2, "NFM 2"),
                new FormOption("", CampaignRewards.Both, "Both campaigns beaten")
            ],
            [.. cars.DistinctBy(c => c.GameId).Select(c => new FormOption(c.GameId, c.ContentHash, c.Name))],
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

    private static string CarFolder => Path.Combine(AppContext.BaseDirectory, "data", "models", "nfmm", "cars");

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
            if (name == skin && Path.Combine(CarFolder, path) is var file && File.Exists(file))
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
