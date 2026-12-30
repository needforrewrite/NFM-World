using JetBrains.Annotations;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;

[assembly: Gamemode(
    Name = "Car Game",
    Description = "Everyone starts in M A S H E E N. Waste somebody to move on to the next, weaker car. The first to waste somebody in the last one, Formula 7, wins. Hits do double damage.",
    PicksCars = true
)]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "cars", Type = typeof(int), Label = "Cars", Description =
    "How many cars to waste somebody with.")]
[assembly: GamemodeConfigPropertyOption("cars", Label = "7", Value = "7")]
[assembly: GamemodeConfigPropertyOption("cars", Label = "2", Value = "2")]
[assembly: GamemodeConfigPropertyOption("cars", Label = "16", Value = "16")]

namespace NFMWorld.Gamemode.CarGame;

internal static class CarGameRules
{
    /// <summary>Strongest first.</summary>
    private static readonly string[] Cars = [
        "nfmm/masheen", "nfmm/king", "nfmm/drmonster", "nfmm/policecops", "nfmm/mustang", "nfmm/leadoxide",
        "nfmm/koolkat", "nfmm/maxrevenge", "nfmm/drifter", "nfmm/audir8", "nfmm/radicalone", "nfmm/canyenaro",
        "nfmm/2000tornados", "nfmm/lescrab", "nfmm/nimi", "nfmm/formula7"
    ];

    /// <summary>Without it a match takes a quarter of an hour, because the later cars hardly dent anything.</summary>
    public static readonly CarModifiers Modifiers = new(Strength: 2);

    /// <summary>The cars of a match, spread evenly from the first to the last.</summary>
    public static string[] Ladder(string? option)
    {
        var count = int.TryParse(option, out var value) && value >= 2 && value <= Cars.Length ? value : 7;
        var ladder = new string[count];
        for (var i = 0; i < count; i++)
            ladder[i] = Cars[i * (Cars.Length - 1) / (count - 1)];

        return ladder;
    }
}

[UsedImplicitly]
public class CarGameServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    private string[] _ladder = [];

    public override void OnPrepare()
    {
        _ladder = CarGameRules.Ladder(Option("cars"));

        foreach (var racer in Racers)
        {
            racer.RespawnSeconds = 3;
            Assign(racer, _ladder[0], CarGameRules.Modifiers);
        }
    }

    public override void OnWasted(MatchRacer victim, MatchRacer? killer, int[] damageBy)
    {
        if (killer is not { Out: false } || Phase != MatchPhase.InProgress)
            return;

        killer.Score++;
        Changed();

        if (killer.Score >= _ladder.Length)
        {
            EndMatch(new[] { killer }, $"{killer.Name} got through every car!");

            return;
        }

        // A killer wasted in the same crash still waits for the respawn.
        Assign(killer, _ladder[killer.Score], killer.Modifiers, repaired: IsPlayerWasted(killer.Info.Id) != true);

        if (killer.Score == _ladder.Length - 1)
            Notice(
                $"{killer.Name} is on the last car!",
                HudMessageKind.Danger,
                4,
                killer,
                "Last car. Waste somebody to win!",
                alarm: true
            );
    }
}

[UsedImplicitly]
public class CarGameGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    private readonly string[] _ladder = CarGameRules.Ladder(config?.GetValueOrDefault("cars")?.ToString());
    private string[]? _names;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player) => BotObjective.Attack;

    private string NameAt(int step)
    {
        _names ??= [.. _ladder.Select(GamemodeCars.Describe)];

        return step < _names.Length ? _names[step] : "-";
    }

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => [
        Readout("CAR", () => Own is { } own ? $"{Math.Min(own.Score + 1, _ladder.Length)} / {_ladder.Length}" : "-"),
        Readout("NEXT CAR", () => Own is not { } own ? "-" : own.Score + 1 < _ladder.Length ? NameAt(own.Score + 1) : "WIN!")
    ];
}
