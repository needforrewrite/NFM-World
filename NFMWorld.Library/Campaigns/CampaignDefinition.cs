using System.Globalization;
using System.Text;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Campaigns;

/// <summary>How a stage fills its grid. Car ids are roster entries.</summary>
public sealed record CampaignAi(
    int Opponents,
    string? Boss,
    string? BossName,
    IReadOnlyList<string> Guaranteed,
    string Weakest,
    string Strongest,
    float Level,
    float DrawDivisor,
    float CullDivisor,
    float MaxCull
);

/// <summary>Which AI drives the opponents, with per-car overrides.</summary>
public sealed record CampaignDrivers(
    string Id,
    Dictionary<string, string> Parameters,
    Dictionary<string, string> CarIds,
    Dictionary<string, Dictionary<string, string>> CarParameters
)
{
    public const string DefaultId = "classic";

    /// <summary>A car with its own AI starts from that car's parameters alone.</summary>
    public AiSpec For(string car)
    {
        var own = CarIds.TryGetValue(car, out var id) && id != Id;
        var parameters = own ? [] : new Dictionary<string, string>(Parameters, StringComparer.Ordinal);

        if (CarParameters.TryGetValue(car, out var overrides))
        {
            foreach (var (key, value) in overrides)
                parameters[key] = value;
        }

        return new AiSpec(id ?? Id, parameters);
    }
}

public sealed record CampaignStage(
    string Stage,
    string Gamemode,
    Dictionary<string, string> Config,
    IReadOnlyList<string> UnlocksStages,
    IReadOnlyList<string> UnlocksCars,
    CampaignAi Ai,
    CampaignDrivers Drivers
);

/// <summary>A bundled campaign, read from <c>data/campaigns/{id}.txt</c>.</summary>
public sealed record CampaignDefinition(
    string Id,
    string Name,
    IReadOnlyList<string> Roster,
    IReadOnlyList<string> AiExcluded,
    IReadOnlyList<string> StartingCars,
    IReadOnlyList<string> StartingStages,
    IReadOnlyList<CampaignStage> Stages
)
{
    public static CampaignDefinition Load(string id)
    {
        var path = $"data/campaigns/{id}.txt";

        if (!TheVFS.VFS.FileExists(path))
            throw new InvalidDataException($"Campaign file {path} is missing.");

        return Parse(id, Encoding.UTF8.GetString(TheVFS.VFS.ReadAllBytes(path)));
    }

    public static CampaignDefinition Parse(string id, string text)
    {
        var header = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var stages = new List<CampaignStage>();
        StageBuilder? stage = null;
        var lineNumber = 0;

        InvalidDataException Error(string message) => new($"{id}.txt line {lineNumber}: {message}");

        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim().TrimStart('﻿');

            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            var open = line.IndexOf('(');

            if (open <= 0 || line[^1] != ')')
                throw Error($"expected directive(...), got '{line}'.");

            var directive = line[..open];
            var args = BracketParser.GetStrings(line).ToArray();

            for (var i = 0; i < args.Length; i++)
                args[i] = args[i].Trim();

            if (args.Any(a => a.Length == 0))
                throw Error($"empty argument in '{line}'.");

            switch (directive)
            {
                case "name" or "roster" or "aiexclude" or "startcars" or "startstages" when stage is null:
                    header[directive] = args;

                    break;
                case "stage":
                    if (stage is not null)
                        stages.Add(stage.Build(Error));
                    stage = new StageBuilder(args[0]);

                    break;
                case "gamemode" or "rule" or "unlockstages" or "unlockcars" or "opponents" or "boss" or "guarantee"
                    or "pool" or "weighting" or "ai" or "aiparam" or "carai" or "carparam":

                    if (stage is null)
                        throw Error($"{directive} before the first stage.");

                    try
                    {
                        stage.Add(directive, args);
                    }
                    catch (Exception ex) when (ex is FormatException or OverflowException or IndexOutOfRangeException)
                    {
                        throw Error($"bad arguments in '{line}'.");
                    }

                    break;
                default:

                    throw Error($"unknown or misplaced directive '{directive}'.");
            }
        }

        if (stage is not null)
            stages.Add(stage.Build(Error));

        string[] Required(string key)
            => header.TryGetValue(key, out var value) ? value : throw Error($"missing {key}.");

        var name = string.Join(",", Required("name"));
        var roster = Required("roster");

        if (stages.Count == 0)
            throw Error("no stages.");

        return new CampaignDefinition(
            id,
            name,
            roster,
            header.GetValueOrDefault("aiexclude", []),
            Required("startcars"),
            Required("startstages"),
            stages
        );
    }

    private sealed class StageBuilder(string id)
    {
        private readonly Dictionary<string, string> _config = new(StringComparer.Ordinal);
        private string? _gamemode;
        private string[] _unlocksStages = [];
        private string[] _unlocksCars = [];
        private int? _opponents;
        private string? _boss;
        private string? _bossName;
        private string[] _guaranteed = [];
        private (string Weakest, string Strongest)? _pool;
        private float[]? _weighting;
        private string _ai = CampaignDrivers.DefaultId;
        private readonly Dictionary<string, string> _aiParameters = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _carAis = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, string>> _carParameters = new(StringComparer.Ordinal);

        public void Add(string directive, string[] args)
        {
            switch (directive)
            {
                case "gamemode":
                    _gamemode = args[0];

                    break;
                case "rule":
                    _config[args[0]] = args[1];

                    break;
                case "unlockstages":
                    _unlocksStages = args;

                    break;
                case "unlockcars":
                    _unlocksCars = args;

                    break;
                case "opponents":
                    _opponents = int.Parse(args[0], CultureInfo.InvariantCulture);

                    break;
                case "boss":
                    _boss = args[0];
                    _bossName = args.Length > 1 ? args[1] : null;

                    break;
                case "guarantee":
                    _guaranteed = args;

                    break;
                case "pool":
                    _pool = (args[0], args[1]);

                    break;
                case "weighting":
                    _weighting = [Number(args[0]), Number(args[1]), Number(args[2]), Number(args[3])];

                    break;
                case "ai":
                    _ai = args[0];

                    break;
                case "aiparam":
                    _aiParameters[args[0]] = Rest(args, 1);

                    break;
                case "carai":
                    _carAis[args[0]] = args[1];

                    break;
                case "carparam":
                    if (!_carParameters.TryGetValue(args[0], out var car))
                        _carParameters[args[0]] = car = new Dictionary<string, string>(StringComparer.Ordinal);
                    car[args[1]] = Rest(args, 2);

                    break;
            }
        }

        private static float Number(string value) => float.Parse(value, CultureInfo.InvariantCulture);

        /// <summary>A parameter value may itself hold commas.</summary>
        private static string Rest(string[] args, int from)
            => args.Length > from ? string.Join(",", args[from..]) : throw new FormatException();

        public CampaignStage Build(Func<string, InvalidDataException> error)
        {
            if (_gamemode is null || _opponents is not { } opponents || _pool is not { } pool || _weighting is not { } w)
                throw error($"stage {id} needs gamemode, opponents, pool and weighting.");

            return new CampaignStage(
                id,
                _gamemode,
                _config,
                _unlocksStages,
                _unlocksCars,
                new CampaignAi(
                    opponents,
                    _boss,
                    _bossName,
                    _guaranteed,
                    pool.Weakest,
                    pool.Strongest,
                    w[0],
                    w[1],
                    w[2],
                    w[3]
                ),
                new CampaignDrivers(_ai, _aiParameters, _carAis, _carParameters)
            );
        }
    }
}
