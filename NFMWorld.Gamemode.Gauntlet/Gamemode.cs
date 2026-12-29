using JetBrains.Annotations;
using NFMWorld.Gamemode.Gauntlet;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Gauntlet",
    Description = "Reach the finish while one overpowered hunter, who always comes back, tries to destroy everyone."
)]

[assembly: GamemodeCarRole("Hunter", Cars = GauntletRules.HunterCars, Description =
    "3x health, 2.5x damage, full power, back in 5 seconds")]
[assembly: GamemodeCarRole("Racers", Description = "No second chances")]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "laps", Type = typeof(int), Label = "Laps (0 = stage default)", Description =
    "Laps to finish.")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "20", Value = "20")]

namespace NFMWorld.Gamemode.Gauntlet;

internal static class GauntletRules
{
    public const string HunterCars = "nfmm/drmonster,nfmm/king,nfmm/policecops";
    public const int Hunter = 1;
}

[UsedImplicitly]
public class GauntletServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;
    public override int Laps => Option("laps", 0, 1, 20) is > 0 and var laps ? laps : base.Laps;

    // One racer left still has to make it to the finish.
    public override bool EndsWithLastStanding => false;

    public override bool Races(MatchRacer racer) => racer.Role != GauntletRules.Hunter;

    public override void OnPrepare()
    {
        if (Racers.Length < 2 || PickRandom(_ => true) is not { } hunter)
            return;
        Assign(
            hunter,
            GamemodeCars.Pick(GauntletRules.HunterCars, hunter.Info.CarName),
            new CarModifiers(Health: 3, Strength: 2.5f, FullPower: true),
            GauntletRules.Hunter,
            new Color3(120, 0, 0),
            repaired: true
        );
        hunter.RespawnSeconds = 5;
    }

    public override void OnStart()
    {
        if (Racers.FirstOrDefault(racer => !Races(racer)) is { } hunter)
            Notice(
                $"{hunter.Name} is the hunter. Get to the finish!",
                HudMessageKind.Danger,
                5,
                hunter,
                "You are the hunter. Waste them all!",
                alarm: true
            );
    }

    public override void OnTick()
    {
        var left = StillIn();
        if (left.Length > 0 && left.All(racer => !Races(racer)))
            EndMatch(left, $"{left[0].Name} hunted everyone down!");
    }

    public override void OnFinished(MatchRacer racer) => EndMatch(new[] { racer }, $"{racer.Name} made it through the gauntlet!");
}

[UsedImplicitly]
public class GauntletGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;

    private static readonly HudTeam Hunter = new("Hunter", new Color3(255, 60, 45));
    private static readonly HudTeam Racers = new("Racers left", new Color3(70, 150, 255), "Racer");

    public override HudTeam? TeamFor(ClientSidePlayer player) => Races(player.Index) ? Racers : Hunter;

    public override bool Races(int slot) => RoleOf(slot) != GauntletRules.Hunter;

    public override Color3? HighlightFor(int slot) => Races(slot) ? null : new Color3(255, 40, 30);

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => Races(player.Index) ? BotObjective.Race : BotObjective.Attack;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[]
    {
        OwnReadout("YOU ARE", () => ClientPlayer is not { } player ? "WATCHING" : Races(player.Index) ? "A RACER" : "THE HUNTER"),
        CountReadout(Racers)
    };
}
