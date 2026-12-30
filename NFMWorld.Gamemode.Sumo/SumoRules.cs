using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;

// Compiled into both Sumo and Team Sumo; the base class plays by teams when the roster has them.
namespace NFMWorld.Gamemode.Sumo;

internal static class SumoRules
{
    public const string Arena = "arenas/sumo";

    /// <summary>Spacing of the arena's tiles.</summary>
    public const int Tile = 1600;

    /// <summary>Distance from the centre to the middle of the outermost tiles.</summary>
    public const int Radius = 7 * Tile;

    /// <summary>A full-strength ram throws a car right across the platform.</summary>
    public const float Knockback = 0.35f;
}

public abstract class SumoServerRules(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    private int _radius;

    private int Interval => Option("interval", 20, 10, 60);

    public override void OnPrepare()
    {
        _radius = SumoRules.Radius;
        foreach (var racer in Racers)
            SetModifiers(racer, new CarModifiers(Health: 5, Knockback: SumoRules.Knockback));
    }

    public override void OnStart() => SetFuse(Interval);

    public override void OnTick()
    {
        // The middle tile stays, so there is always something to fight over.
        var next = Math.Max(1, _radius - SumoRules.Tile);

        if (FuseEndsAt - Tick == 5 * TicksInSecond)
        {
            WarnArena(next);
            Notice("The platform is about to shrink!", HudMessageKind.Warning, alarm: true);
        }

        if (!TakeBurntFuse())
            return;
        _radius -= SumoRules.Tile;
        ShrinkArena(next);
        if (_radius > 0)
            SetFuse(Interval);
    }
}

public abstract class SumoClientRules(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool ShowsScores => false;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player) => BotObjective.Attack;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets()
    {
        yield return Readout(
            "PLATFORM SHRINKS IN",
            () => State is { FuseSeconds: >= 0 } state ? $"{state.FuseSeconds} s" : "-"
        );
        var teams = Players.Select(TeamFor).OfType<HudTeam>().Distinct().ToArray();

        if (teams.Length == 0)
        {
            yield return Readout("STILL ON IT", () => $"{Players.Count(player => StateOf(player.Index) is { Out: false })}");

            yield break;
        }

        yield return OwnReadout("YOUR TEAM", () => GamemodeTeams.Name(ClientPlayer?.Info.Team ?? 0).ToUpperInvariant());

        foreach (var team in teams)
            yield return CountReadout(team);
    }
}
