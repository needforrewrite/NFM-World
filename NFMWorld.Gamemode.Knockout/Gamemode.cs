using JetBrains.Annotations;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;

[assembly: Gamemode(
    Name = "Knockout Race",
    Description = "As many laps as there are players, and whoever is last at the end of each lap is out. Nobody respawns."
)]

namespace NFMWorld.Gamemode.Knockout;

[UsedImplicitly]
public class KnockoutServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    private int _lap = 1;

    public override bool Racing => true;
    public override int Laps => Players.Count;

    public override void OnPrepare() => _lap = 1;

    // Every tick, because a wrecked car can leave one racer behind just as well as a finished lap.
    public override void OnTick()
    {
        while (true)
        {
            var left = StillIn();

            if (left.Length < 2 || left.Count(racer => racer.Lap >= _lap) < left.Length - 1)
                return;

            // Nobody is missing when the one who would have been last was wasted on the way.
            if (left.FirstOrDefault(racer => racer.Lap < _lap) is { } last)
            {
                Eliminate(last);
                Notice(
                    $"{last.Name} was last and is out!",
                    HudMessageKind.Warning,
                    racer: last,
                    ownText: "You were last: you are out!"
                );
            }

            _lap++;
        }
    }
}

[UsedImplicitly]
public class KnockoutGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player) => BotObjective.Race;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[] { Readout("LAST PLACE", LastPlace) };

    private string LastPlace()
    {
        var last = -1;

        for (var slot = 0; slot < Players.Count; slot++)
            if (StateOf(slot) is { Out: false } racer && (last < 0 || racer.Place > StateOf(last)!.Place))
                last = slot;

        return last < 0 ? "" : last == ClientPlayer?.Index ? "YOU!" : NameOf(last);
    }
}
