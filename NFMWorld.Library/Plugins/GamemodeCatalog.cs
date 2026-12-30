using System.Collections.Concurrent;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Plugins;

/// <summary>
/// The gamemodes this build ships, and the config each one declares. The create dialog reads
/// this to render its options, so it never has to know what a gamemode's settings are.
/// </summary>
/// <remarks>
/// A gamemode is loaded to read its schema, then released: the plugin belongs to a race, not
/// to the menu. Reading it is the lobby phase's job (<see cref="ConfigFields"/>), never a
/// view's: a view slot re-runs for reasons the schema does not depend on, and each run would
/// load and unload the plugin again.
/// </remarks>
public static class GamemodeCatalog
{
    public static IReadOnlyList<PvpRulePreset> PvpPresets { get; } =
    [
        new("Racing", "racing"),
        new("Ghost Racing", "racing", GhostRacing: true),
        new("Wasting", "wasting", Fixing: "none", Walls: "1"),
        new("Both", "both", Fixing: "none", Walls: "7")
    ];

    public static Dictionary<string, string> DefaultRules(IEnumerable<GamemodeConfigField> fields)
    {
        var rules = new Dictionary<string, string>();
        foreach (var field in fields)
            rules.TryAdd(field.Name, field.Choices[0].Value);

        return rules;
    }

    public static string DisplayName(string id) => id switch
    {
        DefaultGamemodes.PvP => "PvP",
        DefaultGamemodes.Deathmatch => "Deathmatch",
        DefaultGamemodes.TimeTrial => "Time Trial",
        DefaultGamemodes.Rocket => "Rocket Madness",
        DefaultGamemodes.Knockout => "Knockout Race",
        DefaultGamemodes.Bomb => "Pass the Bomb",
        DefaultGamemodes.Stunts => "Stunt Challenge",
        DefaultGamemodes.Gauntlet => "Gauntlet",
        DefaultGamemodes.Escort => "Escort",
        DefaultGamemodes.Sumo => "Sumo",
        DefaultGamemodes.TeamSumo => "Team Sumo",
        DefaultGamemodes.Zombie => "Zombie",
        DefaultGamemodes.Undead => "Undead Uprising",
        DefaultGamemodes.CarGame => "Car Game",
        DefaultGamemodes.RandomRaces => "Random Races",
        DefaultGamemodes.Juggernaut => "Juggernaut",
        _ when RadpackReader.IsArchiveId(id) => Info(id)?.Name ?? "Archive gamemode",
        _ => id
    };

    // Shipped and archive gamemodes do not change while the game runs; a local one may be rebuilt.
    private static readonly ConcurrentDictionary<string, GamemodeInfo> KnownInfo = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, GamemodeSummary> KnownSummaries = new(StringComparer.Ordinal);

    /// <summary>
    /// What a shipped gamemode declares, for a server that has no plugin files.
    /// </summary>
    public static GamemodeInfo StockInfo(string id) => new(
        DisplayName(id),
        Teams: id is DefaultGamemodes.Escort or DefaultGamemodes.TeamSumo ? 2 : 0,
        Arena: id is DefaultGamemodes.Sumo or DefaultGamemodes.TeamSumo ? "arenas/sumo" : null,
        HandsOutCars: id is DefaultGamemodes.Gauntlet or DefaultGamemodes.Escort or DefaultGamemodes.Zombie
            or DefaultGamemodes.Juggernaut or DefaultGamemodes.RandomRaces,
        PicksCars: id is DefaultGamemodes.RandomRaces or DefaultGamemodes.CarGame
    );

    /// <summary>The description and car roles of an installed or downloaded gamemode; empty when it is neither.</summary>
    public static GamemodeSummary Summary(string id)
    {
        if (KnownSummaries.TryGetValue(id, out var known))
            return known;

        if (ReadAssembly(id) is not { } assembly)
            return GamemodeSummary.Empty;

        var summary = GamemodeInfo.ReadSummary(assembly);
        if (MultiplayerContentPolicy.IsAcceptedGamemode(id))
            KnownSummaries[id] = summary;

        return summary;
    }

    /// <summary>What an installed or already downloaded gamemode declares; null when it is neither.</summary>
    public static GamemodeInfo? Info(string id)
    {
        if (KnownInfo.TryGetValue(id, out var known))
            return known;

        var info = ReadAssembly(id) is { } assembly ? GamemodeInfo.Read(assembly) : null;
        if (info is not null && MultiplayerContentPolicy.IsAcceptedGamemode(id))
            KnownInfo[id] = info;

        return info;
    }

    private static byte[]? ReadAssembly(string id)
    {
        var archive = RadpackReader.IsArchiveId(id);
        var path = PluginPaths.For("gamemodes", id, "gamemode.dll");
        var package = PluginPaths.PackageFor("gamemodes", id, "gamemode.radpack");

        try
        {
            if (!archive && VFS.FileExists(path))
                return VFS.ReadAllBytes(path);
            if (archive ? ContentCache.IsPrepared(id) : VFS.FileExists(package))
                return (RadpackReader.Read(package, RadpackType.GamemodePackage) as RadpackGamemode)?.Assembly;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            Logging.Warning($"Could not read gamemode {id}: {ex.Message}");
        }

        return null;
    }

    /// <summary>Why a gamemode cannot be played alone, or null when it can.</summary>
    public static string? SingleplayerRefusal(string id)
        => Info(id) is { MinPlayers: > 1 } info
            ? $"{info.Name} needs at least {info.MinPlayers} players, so it can only be played online."
            : null;

    /// <summary>
    /// Reads an archive gamemode's attributes without installing it. Throws
    /// <see cref="InvalidDataException"/> with a reason the player can read.
    /// </summary>
    public static async Task<GamemodeInfo> DownloadInfoAsync(ArchiveContentClient client, string id, CancellationToken ct)
    {
        if (KnownInfo.TryGetValue(id, out var known))
            return known;

        var hash = id[RadpackReader.ArchivePrefix.Length..];

        if (await client.MetadataAsync(hash, ct) is not { Eligible: true })
            throw new InvalidDataException("That gamemode is not publicly available on the Archive.");

        var bytes = await client.DownloadAsync(hash, RadpackLimits.MaxCompressedBytes, ct);
        var package = RadpackReader.Read(
            bytes,
            id,
            RadpackType.GamemodePackage,
            RadpackLimits.MaxCompressedBytes,
            RadpackLimits.MaxDecompressedBytes
        ) as RadpackGamemode;
        var info = package is null ? null : GamemodeInfo.Read(package.Assembly);

        return KnownInfo[id] = info ?? throw new InvalidDataException("That upload is not a gamemode.");
    }

    /// <summary>
    /// Loads <paramref name="gamemodeId"/> to read its config schema. Returns an empty list if
    /// the plugin is missing or declares nothing; the caller is not told which.
    /// </summary>
    public static IReadOnlyList<GamemodeConfigProperty> ConfigProperties(string gamemodeId)
    {
        // The schema is the only thing wanted here, so the plugin is loaded and released at
        // once: a missing or broken plugin costs the dialog its options, not the menu.
        var plugin = GamemodePlugin.Load(
            gamemodeId,
            PluginPaths.For("gamemodes", gamemodeId, "gamemode.dll"),
            PluginPaths.PackageFor("gamemodes", gamemodeId, "gamemode.radpack")
        );

        if (plugin is null)
            return [];

        try
        {
            return [.. plugin.ConfigProperties];
        }
        finally
        {
            plugin.Unload();
        }
    }

    /// <summary>
    /// <see cref="ConfigProperties"/> projected to plain records, keeping only the fields that
    /// offer valid choices for the editor.
    /// </summary>
    public static IReadOnlyList<GamemodeConfigField> ConfigFields(string gamemodeId) =>
        [.. ConfigProperties(gamemodeId)
            .Where(property => property.Options.Count > 0)
            .Select(property => new GamemodeConfigField(
                    property.Name,
                    property.Label,
                    [.. property.Options.Select(option => new GamemodeConfigChoice(option.Label, option.Value))],
                    IntegerInput: property.Type == typeof(int),
                    property.VisibleWhenProperty,
                    property.VisibleWhenValue,
                    property.InvertVisibility
                )
            ),
            new GamemodeConfigField(
                MultiplayerCarRestriction.RuleName,
                "Car restrictions",
                [.. MultiplayerCarRestriction.Options.Select(option => new GamemodeConfigChoice(option.Label, option.Id))]
            ),
            new GamemodeConfigField(
                LagPredictionRule.RuleName,
                "Lag prediction",
                [
                    new GamemodeConfigChoice("On", LagPredictionRule.EnabledValue),
                    new GamemodeConfigChoice("Off", LagPredictionRule.DisabledValue)
                ]
            )];
}

public sealed record PvpRulePreset(
    string Label,
    string Constraint,
    bool GhostRacing = false,
    string Fixing = "unlimited",
    string Walls = "off")
{
    public Dictionary<string, string> Apply(IEnumerable<GamemodeConfigField> fields)
    {
        var rules = GamemodeCatalog.DefaultRules(fields);
        rules["constraint"] = Constraint;
        rules["ghost_racing"] = GhostRacing ? "on" : "off";
        rules["fixing"] = Fixing;
        rules["walls"] = Walls;

        return rules;
    }

    public bool Matches(IEnumerable<GamemodeConfigField> fields, IReadOnlyDictionary<string, string> rules)
        => Apply(fields).All(setting => rules.GetValueOrDefault(setting.Key) == setting.Value);
}

/// <summary>One value a gamemode's config field offers.</summary>
public sealed record GamemodeConfigChoice(string Label, string Value);

/// <summary>
/// A config field as the create dialog renders it. Copied out of the plugin, so holding one
/// cannot keep the plugin's assembly loaded.
/// </summary>
public sealed record GamemodeConfigField(
    string Name,
    string Label,
    IReadOnlyList<GamemodeConfigChoice> Choices,
    bool IntegerInput = false,
    string? VisibleWhenProperty = null,
    string? VisibleWhenValue = null,
    bool InvertVisibility = false
)
{
    public bool IsVisible(Func<string, string?> getValue)
    {
        if (VisibleWhenProperty is not { } property)
            return true;
        var matches = getValue(property) is { } value && value == VisibleWhenValue;

        return matches != InvertVisibility;
    }
}
