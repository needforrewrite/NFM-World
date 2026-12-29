using JetBrains.Annotations;
using NFMWorld.Gamemode.Escort;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Escort",
    Description = "Two teams race to get their slow, weak car over the finish line. Escorts can guard it or go after the other team.",
    Teams = 2
)]

[assembly: GamemodeCarRole("Escorted car", Cars = EscortRules.WeakCars, Description =
    "One per team, deals little damage. Its finish wins the race, its loss ends it")]
[assembly: GamemodeCarRole("Escorts", Cars = EscortRules.StrongCars, Description = "1.5x health and damage, back in 5 seconds")]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "laps", Type = typeof(int), Label = "Laps (0 = stage default)", Description =
    "Laps to finish.")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "20", Value = "20")]
[assembly: GamemodeConfigProperty(Name = "headstart", Type = typeof(int), Label = "Escorted head start (seconds)", Description =
    "How long the escorts are held at the start.")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "3", Value = "3")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "0", Value = "0")]

namespace NFMWorld.Gamemode.Escort;

internal static class EscortRules
{
    public const string WeakCars = "nfmm/nimi,nfmm/canyenaro,nfmm/2000tornados";
    public const string StrongCars = "nfmm/audir8,nfmm/mustang,nfmm/drifter,nfmm/drmonster";
    public const int Escorted = 1;
    public const int Escort = 2;
}

[UsedImplicitly]
public class EscortServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;
    public override int Laps => Option("laps", 0, 1, 20) is > 0 and var laps ? laps : base.Laps;

    private int _holdEndsAt = -1;
    private int _heldShown;
    private MatchRacer[] _held = [];

    public override void OnPrepare()
    {
        for (var team = 1; team <= 2; team++)
        {
            var number = team;

            if (PickRandom(racer => racer.Team == number) is not { } escorted)
                continue;

            foreach (var racer in TeamOf(team))
            {
                if (racer == escorted)
                    MakeEscorted(racer);
                else
                    MakeEscort(racer);
            }
        }
    }

    private void MakeEscorted(MatchRacer racer)
    {
        Assign(
            racer,
            PickCar(EscortRules.WeakCars, racer),
            new CarModifiers(Strength: 0.6f),
            EscortRules.Escorted,
            repaired: true
        );
        racer.RespawnSeconds = -1;
    }

    private void MakeEscort(MatchRacer racer)
    {
        Assign(
            racer,
            PickCar(EscortRules.StrongCars, racer),
            new CarModifiers(Health: 1.5f, Strength: 1.5f),
            EscortRules.Escort,
            repaired: true
        );
        racer.RespawnSeconds = 5;
    }

    public override void OnStart()
    {
        var headStart = Option("headstart", 5, 0, 10);
        _held = [.. Racers.Where(racer => racer.Role == EscortRules.Escort)];

        if (headStart > 0 && _held.Length > 0)
        {
            _holdEndsAt = Tick + headStart * TicksInSecond;
            _heldShown = headStart;
            foreach (var racer in _held)
                Hold(racer, headStart);
        }

        foreach (var racer in Racers)
            if (racer.Role == EscortRules.Escorted)
                Notice(
                    "Get your team's weak car to the finish!",
                    seconds: 5,
                    racer: racer,
                    ownText: "Your team needs you at the finish. Stay alive!"
                );
    }

    public override void OnTick()
    {
        if (_holdEndsAt < 0)
            return;
        var remaining = Math.Max(0, (int)Math.Ceiling((_holdEndsAt - Tick) / (double)TicksInSecond));

        if (remaining == _heldShown)
            return;
        _heldShown = remaining;
        foreach (var racer in _held)
            Hold(racer, remaining);

        if (remaining > 0)
            return;
        _holdEndsAt = -1;
        Notice("The escorts are off!", HudMessageKind.Warning, alarm: true);
    }

    public override void OnWasted(MatchRacer victim, MatchRacer? killer, int[] damageBy)
    {
        if (victim.Role != EscortRules.Escorted)
            return;
        foreach (var racer in TeamOf(victim.Team))
            Eliminate(racer);
        Notice($"{GamemodeTeams.Name(victim.Team)} team lost {victim.Name}!", HudMessageKind.Danger, 4);
    }

    public override void OnFinished(MatchRacer racer)
    {
        if (racer.Role == EscortRules.Escorted)
            EndMatch(TeamOf(racer.Team), $"{racer.Name} brought it home for the {GamemodeTeams.Name(racer.Team)} team!");
    }

    public override void OnLeft(MatchRacer racer)
    {
        // Somebody else on the team takes over the weak car.
        if (racer.Role == EscortRules.Escorted
            && PickRandom(other => !other.Out && other.Team == racer.Team) is { } successor)
        {
            MakeEscorted(successor);
            Notice(
                $"{successor.Name} drives the {GamemodeTeams.Name(racer.Team)} team's weak car now.",
                racer: successor,
                ownText: "You drive the weak car now. Get to the finish!"
            );
        }
    }
}

[UsedImplicitly]
public class EscortGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;

    public override Color3? HighlightFor(int slot)
        => RoleOf(slot) == EscortRules.Escorted ? GamemodeTeams.Color(Players[slot].Info.Team) : null;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => RoleOf(player.Index) == EscortRules.Escort ? BotObjective.Attack : BotObjective.Race;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[]
    {
        OwnReadout("YOUR TEAM", () => GamemodeTeams.Name(ClientPlayer?.Info.Team ?? 0).ToUpperInvariant()),
        Readout("YOU ARE", () => ClientPlayer is not { } player ? "WATCHING"
            : RoleOf(player.Index) == EscortRules.Escorted ? "ESCORTED" : "AN ESCORT"),
        Readout("BRING HOME", BringHome),
        Readout(
            "HEAD START",
            () => State is { } state && state.Racers.Any(racer => racer.HeldSeconds > 0)
                ? $"{state.Racers.Max(racer => racer.HeldSeconds)} s"
                : "-"
        )
    };

    private string BringHome()
    {
        foreach (var player in Players)
            if (RoleOf(player.Index) == EscortRules.Escorted
                && StateOf(player.Index) is { Out: false }
                && player.Info.Team == ClientPlayer?.Info.Team)
                return player == ClientPlayer ? "YOURSELF" : player.Info.PlayerName;

        return "-";
    }
}
