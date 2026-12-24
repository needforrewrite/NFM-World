using System.Globalization;
using System.Text;
using NFMWorldLibrary.Gamemodes;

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
)
{
    public string? Title { get; init; }
}

/// <summary>A campaign file. Custom ones carry an <c>id()</c> directive and may be incomplete drafts.</summary>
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
    public const string CustomPrefix = "custom:";
    public const string UserDirectory = "data/campaigns/user";

    public string Description { get; init; } = "";
    public bool Bundled { get; init; } = true;

    /// <summary>Names of the player's campaign files, without extension.</summary>
    public static IReadOnlyList<string> LocalFiles()
    {
        try
        {
            return
            [
                .. TheVFS.VFS.EnumerateFiles(UserDirectory, "*.txt")
                .Select(path => Path.GetFileNameWithoutExtension(path))
                .Order(StringComparer.OrdinalIgnoreCase)
            ];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public static CampaignDefinition LoadLocal(string fileName)
    {
        var path = $"{UserDirectory}/{fileName}.txt";

        if (!TheVFS.VFS.FileExists(path))
            throw new InvalidDataException($"Campaign file {path} is missing.");

        return Parse(fileName, Encoding.UTF8.GetString(TheVFS.VFS.ReadAllBytes(path)));
    }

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
        string? name = null;
        var description = "";
        Guid? custom = null;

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
            var value = line[(open + 1)..^1].Trim();

            // Free text keeps its commas and parentheses.
            switch (directive)
            {
                case "name" when stage is null:
                    name = value;

                    continue;
                case "description" when stage is null:
                    description = value;

                    continue;
                case "stagename" when stage is not null:
                    stage.Title = value.Length > 0 ? value : null;

                    continue;
                case "id" when stage is null:
                    custom = Guid.TryParseExact(value, "N", out var guid)
                        ? guid
                        : throw Error($"bad id '{value}'.");

                    continue;
            }

            var args = value.Split(',');

            for (var i = 0; i < args.Length; i++)
                args[i] = args[i].Trim();

            if (args.Any(a => a.Length == 0))
                throw Error($"empty argument in '{line}'.");

            switch (directive)
            {
                case "roster" or "aiexclude" or "startcars" or "startstages" when stage is null:
                    header[directive] = args;

                    break;
                case "stage":
                    if (stage is not null)
                        stages.Add(stage.Build(Error, custom is not null));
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
            stages.Add(stage.Build(Error, custom is not null));

        // Drafts may be incomplete; CampaignValidator reports what is missing.
        var draft = custom is not null;

        string[] Required(string key)
            => header.TryGetValue(key, out var found) ? found
                : draft ? []
                : throw Error($"missing {key}.");

        if (!draft && string.IsNullOrEmpty(name))
            throw Error("missing name.");

        var roster = Required("roster");

        if (stages.Count == 0 && !draft)
            throw Error("no stages.");

        return new CampaignDefinition(
            custom is { } own ? CustomPrefix + own.ToString("N") : id,
            name ?? "",
            roster,
            header.GetValueOrDefault("aiexclude", []),
            Required("startcars"),
            Required("startstages"),
            stages
        )
        {
            Description = description,
            Bundled = !draft
        };
    }

    public string Serialize()
    {
        var text = new StringBuilder();

        void Line(string directive, params IEnumerable<string> args)
            => text.Append(directive).Append('(').AppendJoin(',', args).Append(")\n");

        void List(string directive, IReadOnlyList<string> args)
        {
            if (args.Count > 0)
                Line(directive, args);
        }

        static string Flat(string value) => value.ReplaceLineEndings(" ");
        static string Number(float value) => value.ToString(CultureInfo.InvariantCulture);

        if (!Bundled)
            Line("id", Id[CustomPrefix.Length..]);

        Line("name", Flat(Name));

        if (Description.Length > 0)
            Line("description", Flat(Description));

        List("roster", Roster);
        List("aiexclude", AiExcluded);
        List("startcars", StartingCars);
        List("startstages", StartingStages);

        foreach (var stage in Stages)
        {
            var ai = stage.Ai;
            var drivers = stage.Drivers;

            text.Append('\n');
            Line("stage", stage.Stage);

            if (stage.Title is { Length: > 0 } title)
                Line("stagename", Flat(title));

            Line("gamemode", stage.Gamemode);

            foreach (var (key, value) in stage.Config)
            {
                if (value.Length > 0)
                    Line("rule", key, value);
            }

            List("unlockstages", stage.UnlocksStages);
            List("unlockcars", stage.UnlocksCars);
            Line("opponents", ai.Opponents.ToString(CultureInfo.InvariantCulture));

            if (!string.IsNullOrEmpty(ai.Boss))
            {
                if (string.IsNullOrEmpty(ai.BossName))
                    Line("boss", ai.Boss);
                else
                    Line("boss", ai.Boss, Flat(ai.BossName));
            }

            List("guarantee", ai.Guaranteed);

            if (ai.Weakest.Length > 0 && ai.Strongest.Length > 0)
                Line("pool", ai.Weakest, ai.Strongest);

            Line("weighting", Number(ai.Level), Number(ai.DrawDivisor), Number(ai.CullDivisor), Number(ai.MaxCull));

            if (drivers.Id != CampaignDrivers.DefaultId)
                Line("ai", drivers.Id);

            foreach (var (key, value) in drivers.Parameters)
            {
                if (value.Length > 0)
                    Line("aiparam", key, value);
            }

            foreach (var (car, id) in drivers.CarIds)
                Line("carai", car, id);

            foreach (var (car, parameters) in drivers.CarParameters)
            {
                foreach (var (key, value) in parameters)
                {
                    if (value.Length > 0)
                        Line("carparam", car, key, value);
                }
            }
        }

        return text.ToString();
    }

    private sealed class StageBuilder(string id)
    {
        public string? Title;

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

        public CampaignStage Build(Func<string, InvalidDataException> error, bool draft)
        {
            if (!draft && (_gamemode is null || _opponents is null || _pool is null || _weighting is null))
                throw error($"stage {id} needs gamemode, opponents, pool and weighting.");

            var opponents = _opponents ?? 0;
            var pool = _pool ?? ("", "");
            var w = _weighting ?? [1, 10, 10, 0.8f];

            return new CampaignStage(
                id,
                _gamemode ?? "nfmm/pvp",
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
            )
            {
                Title = Title
            };
        }
    }
}
