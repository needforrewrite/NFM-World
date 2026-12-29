using JetBrains.Annotations;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;

[assembly: Gamemode(
    Name = "Stunt Challenge",
    Description = "Every car is indestructible and at full power. Whoever earns the most power from stunts before time runs out wins."
)]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "minutes", Type = typeof(int), Label = "Time limit (minutes)", Description =
    "How long the challenge runs.")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "3", Value = "3")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "1", Value = "1")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "15", Value = "15")]

namespace NFMWorld.Gamemode.Stunts;

[UsedImplicitly]
public class StuntsServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    public override int DurationSeconds => Option("minutes", 3, 1, 15) * 60;

    public override void OnPrepare()
    {
        foreach (var racer in Racers)
        {
            SetModifiers(racer, new CarModifiers(Invulnerable: true, FullPower: true));
            racer.RespawnSeconds = 3;
        }
    }

    public override void OnStunt(MatchRacer racer, int power)
    {
        racer.Score += power;
        Changed();
    }

    public override void OnTimeUp()
    {
        var best = Ranked()[0];
        EndMatch(new[] { best }, $"{best.Name} won with {best.Score} points!");
    }
}

[UsedImplicitly]
public class StuntsGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool ReportsStunts => true;
    public override bool ShowsClock => true;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player) => BotObjective.Stunt;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets()
        => new[] { Readout("STUNT POINTS", () => $"{Own?.Score ?? 0}") };
}
