using System.Reflection;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// What a multiplayer race may use: genuine shipped content, or public archive content named by
/// its canonical hash. A local custom file is never accepted, and a name is never trusted to mean
/// the stock asset it looks like.
/// </summary>
/// <remarks>
/// The lobby applies this at the boundary and the game master applies it again before creating a
/// race, because the lobby's copy of the roster is only a claim from a client. Enforcing it in one
/// place would make the UI the policy.
/// </remarks>
public static class MultiplayerContentPolicy
{
    public const string DefaultCar = "nfmm/radicalone";

    public static IReadOnlyList<string> Gamemodes { get; } =
    [
        DefaultGamemodes.PvP, DefaultGamemodes.Deathmatch, DefaultGamemodes.Rocket, DefaultGamemodes.Knockout,
        DefaultGamemodes.RandomRaces, DefaultGamemodes.Gauntlet, DefaultGamemodes.Escort, DefaultGamemodes.Juggernaut,
        DefaultGamemodes.Zombie, DefaultGamemodes.Undead, DefaultGamemodes.CarGame, DefaultGamemodes.Bomb,
        DefaultGamemodes.Sumo, DefaultGamemodes.TeamSumo, DefaultGamemodes.Stunts
    ];

    // Only NFMM cars ship locally now; the other collections are published archive content, so a
    // world/elo/football id names nothing a client can load.
    private static readonly string[] StockCarPrefixes = ["nfmm/"];

    /// <summary>
    /// The stage ids compiled from the shipped data/stages files. A local custom stage under any
    /// other path is not a stock stage and cannot be raced online without being published.
    /// </summary>
    private static readonly HashSet<string> StockStages = LoadStockStages();

    public static bool IsCanonicalArchiveId(string? id)
        => id is not null && RadpackReader.IsArchiveId(id);

    /// <summary>A shipped car's id, e.g. <c>nfmm/2000tornados</c>.</summary>
    public static bool IsStockCar(string? id)
        => id is not null
           && StockCarPrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.Ordinal))
           && IsSafeId(id);

    public static bool IsStockStage(string? id)
        => id is not null
           && IsSafeId(id)
           && StockStages.Contains(id);

    private static HashSet<string> LoadStockStages()
    {
        var files = typeof(MultiplayerContentPolicy).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(attribute => attribute.Key is "NfmwTimeTrialStages" or "NfmwArenaStages")
            .SelectMany(attribute => (attribute.Value ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries));

        var stages = new HashSet<string>(StringComparer.Ordinal);

        const string prefix = "data/stages/";

        foreach (var entry in files)
        {
            var path = entry.Replace('\\', '/');

            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var id = path[prefix.Length..];
            var extension = id.LastIndexOf('.');

            if (extension > 0)
                id = id[..extension];

            if (id.Length > 0)
                stages.Add(id);
        }

        return stages;
    }

    public static bool IsAcceptedCar(string? id) => IsCanonicalArchiveId(id) || IsStockCar(id);

    public static bool IsAcceptedStage(string? id) => IsCanonicalArchiveId(id) || IsStockStage(id);

    public static bool IsAcceptedGamemode(string? id) => IsCanonicalArchiveId(id)
                                                         || id is not null
                                                         && Gamemodes.Contains(
                                                             id,
                                                             StringComparer.Ordinal
                                                         );

    /// <summary>Keeps a usable car when a client sends one that cannot be raced.</summary>
    public static string CoerceCar(string? id) => IsAcceptedCar(id) ? Normalize(id!) : DefaultCar;

    /// <summary>
    /// The canonical archive assets every participant has to hold before the race can load: the
    /// stage, the gamemode and each distinct car, including those the gamemode may hand out. Shipped ids
    /// need no preparation; they are already on disk.
    /// </summary>
    public static PreparedContent[] RequiredArchiveContent(MatchGameplayInfo info)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var required = new List<PreparedContent>(info.Players.Count + 2);

        if (IsCanonicalArchiveId(info.StageName) && seen.Add(info.StageName))
            required.Add(new PreparedContent { Id = info.StageName, Kind = (byte)AssetKind.Stage });

        if (IsCanonicalArchiveId(info.Gamemode) && seen.Add(info.Gamemode))
            required.Add(new PreparedContent { Id = info.Gamemode, Kind = (byte)AssetKind.Gamemode });

        foreach (var car in info.Players.Values.Select(player => player.CarName).Concat(CarPoolRule.Read(info.Parameters)))
        {
            if (IsCanonicalArchiveId(car) && seen.Add(car))
                required.Add(new PreparedContent { Id = car, Kind = (byte)AssetKind.Car });
        }

        return [.. required];
    }

    /// <summary>
    /// Checks a whole roster before a race is constructed. Returns the reason it was refused, or
    /// null when every slot is usable.
    /// </summary>
    public static string? ValidateMatch(MatchGameplayInfo info)
    {
        if (!IsAcceptedStage(info.StageName))
            return $"Stage '{info.StageName}' is not available for online play.";

        if (!IsAcceptedGamemode(info.Gamemode))
            return $"Gamemode '{info.Gamemode}' is not available for online play.";

        var restriction = MultiplayerCarRestriction.Find(info.Parameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName));

        if (restriction is null)
            return "This game has an invalid car restriction.";

        var pool = CarPoolRule.Read(info.Parameters);

        if (pool.Length > CarPoolRule.MaxCars || pool.Length > 0 && (restriction.Cars is null || !pool.All(restriction.Allows)))
            return "This game has an invalid car pool.";

        foreach (var player in info.Players.Values)
        {
            if (!IsAcceptedCar(player.CarName))
                return $"Car '{player.CarName}' is not available for online play.";

            if (!restriction.Allows(player.CarName))
                return $"{player.PlayerName} needs an eligible car for this game ({restriction.Label}).";
        }

        return null;
    }

    /// <summary>
    /// Rejects anything that is not a plain relative id: a URL, a drive path, a traversal, a
    /// control character or a trailing extension can never name shipped content.
    /// </summary>
    private static bool IsSafeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
            return false;

        if (id.Any(char.IsControl) || id.Contains('\\') || id.Contains(':') || id.Contains('\0'))
            return false;

        if (id.StartsWith('/') || id.StartsWith("./") || id.Contains("//"))
            return false;

        if (id.EndsWith(".rad", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".radpack", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            return false;

        return id.Split('/').All(part => part.Length > 0 && part is not "." and not "..");
    }

    private static string Normalize(string id) => id.Replace('\\', '/').Trim();
}
