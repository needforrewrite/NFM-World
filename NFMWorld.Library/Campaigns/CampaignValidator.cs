using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Campaigns;

/// <summary>A car, stage, AI or gamemode a campaign needs beyond the shipped ones.</summary>
public sealed record CampaignReference(AssetKind Kind, string Id);

public static class CampaignValidator
{
    public const int MaxCars = 64;
    public const int MaxStages = 64;
    public const int MaxOpponents = 6;
    public const int MaxName = 80;
    public const int MaxDescription = 2000;

    private static readonly string[] ShippedGamemodes =
        ["nfmm/pvp", "nfmm/deathmatch", "nfmm/rocket", "nfmm/timetrial"];

    public static IReadOnlyList<string> Validate(CampaignDefinition c)
    {
        var errors = new List<string>();
        var roster = c.Roster.ToList();
        var stageIds = c.Stages.Select(s => s.Stage).ToHashSet(StringComparer.Ordinal);

        if (c.Name.Length is 0 or > MaxName)
            errors.Add($"The name must be 1 to {MaxName} characters.");

        if (c.Description.Length > MaxDescription)
            errors.Add($"The description is longer than {MaxDescription} characters.");

        if (roster.Count is 0 or > MaxCars || roster.Distinct().Count() != roster.Count)
            errors.Add($"The roster needs 1 to {MaxCars} different cars.");

        if (c.Stages.Count is 0 or > MaxStages || stageIds.Count != c.Stages.Count)
            errors.Add($"The campaign needs 1 to {MaxStages} different stages.");

        // A comma would split an id in two when the file is read back.
        if (roster.Concat(stageIds).Any(id => id.Length == 0 || id.AsSpan().IndexOfAny(',', '\r', '\n') >= 0))
            errors.Add("Car and stage ids cannot be empty or contain commas.");

        Subset(c.StartingCars, roster, "Starting cars", required: true);
        Subset(c.StartingStages, stageIds, "Starting stages", required: true);
        Subset(c.AiExcluded, roster, "Excluded cars", required: false);

        var reachable = c.StartingStages.ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<string>(reachable);

        while (pending.TryDequeue(out var id))
        {
            foreach (var next in c.Stages.Where(s => s.Stage == id).SelectMany(s => s.UnlocksStages))
            {
                if (reachable.Add(next))
                    pending.Enqueue(next);
            }
        }

        for (var i = 0; i < c.Stages.Count; i++)
        {
            var stage = c.Stages[i];
            var ai = stage.Ai;
            var at = $"Stage {i + 1}";

            if (!reachable.Contains(stage.Stage))
                errors.Add($"{at} can never be unlocked.");

            Subset(stage.UnlocksStages, stageIds, $"{at}: unlocked stages", required: false);
            Subset(stage.UnlocksCars, roster, $"{at}: unlocked cars", required: false);
            Subset(ai.Guaranteed, roster, $"{at}: guaranteed cars", required: false);
            Subset(stage.Drivers.CarIds.Keys, roster, $"{at}: per-car AIs", required: false);
            Subset(stage.Drivers.CarParameters.Keys, roster, $"{at}: per-car AI settings", required: false);

            if (ai.Opponents is < 0 or > MaxOpponents)
                errors.Add($"{at}: opponents must be 0 to {MaxOpponents}.");

            if (ai.Boss is { } boss && !roster.Contains(boss))
                errors.Add($"{at}: the boss car is not in the roster.");

            var weakest = roster.IndexOf(ai.Weakest);
            var strongest = roster.IndexOf(ai.Strongest);

            if (weakest < 0 || strongest < 0)
                errors.Add($"{at}: the opponent pool cars must be in the roster.");
            else if (weakest > strongest)
                errors.Add($"{at}: the weakest pool car is listed after the strongest.");

            if (!(ai.DrawDivisor > 0) || !(ai.CullDivisor > 0))
                errors.Add($"{at}: the weighting divisors must be above zero.");

            if (stage.Gamemode.Length == 0 || stage.Gamemode == "nfmm/timetrial")
                errors.Add($"{at}: pick a gamemode that races opponents.");
            else if (stage.Gamemode == "nfmm/rocket" && ai.Opponents != 0)
                errors.Add($"{at}: Rocket takes no opponents.");
        }

        return errors;

        void Subset(IEnumerable<string> values, IEnumerable<string> allowed, string what, bool required)
        {
            var list = values.ToList();

            if (required && list.Count == 0)
                errors.Add($"{what}: pick at least one.");
            else if (list.Except(allowed).Any())
                errors.Add($"{what} include something the campaign does not have.");
        }
    }

    public static IReadOnlyList<CampaignReference> References(CampaignDefinition c)
    {
        var references = new List<CampaignReference>();
        var seen = new HashSet<CampaignReference>();

        void Add(AssetKind kind, string id)
        {
            var reference = new CampaignReference(kind, id);

            if (id.Length > 0 && !IsShipped(reference) && seen.Add(reference))
                references.Add(reference);
        }

        foreach (var car in c.Roster)
            Add(AssetKind.Car, car);

        foreach (var stage in c.Stages)
        {
            Add(AssetKind.Stage, stage.Stage);
            Add(AssetKind.Gamemode, stage.Gamemode);
            Add(AssetKind.Ai, stage.Drivers.Id);

            foreach (var id in stage.Drivers.CarIds.Values)
                Add(AssetKind.Ai, id);
        }

        return references;
    }

    public static bool IsPublishableReference(CampaignReference reference)
        => RadpackReader.IsArchiveId(reference.Id);

    public static bool IsShipped(CampaignReference reference)
        => reference.Kind switch
        {
            AssetKind.Car => reference.Id.StartsWith("nfmm/", StringComparison.Ordinal),
            AssetKind.Stage => !reference.Id.StartsWith("user/", StringComparison.Ordinal)
                               && !RadpackReader.IsArchiveId(reference.Id)
                               && TheVFS.VFS.FileExists($"data/stages/{reference.Id}.txt"),
            AssetKind.Ai => reference.Id is "classic" or "el_stupido",
            AssetKind.Gamemode => ShippedGamemodes.Contains(reference.Id),
            _ => false
        };
}
