using JetBrains.Annotations;
using NFMWorld.Gamemode.Zombie;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Zombie",
    Description = "One strong zombie against a field of weak cars. Anyone who is wasted joins the zombies. Survive until time runs out."
)]

[assembly: GamemodeCarRole("Zombies", Cars = ZombieRules.ZombieCars, Description =
    "2x health, 1.5x damage, full power, back in 3 seconds")]
[assembly: GamemodeCarRole("Survivors", Cars = ZombieRules.SurvivorCars, Description = "Half damage, one life")]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "minutes", Type = typeof(int), Label = "Time limit (minutes)", Description =
    "How long the survivors have to last.")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "1", Value = "1")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "15", Value = "15")]

namespace NFMWorld.Gamemode.Zombie;

internal static class ZombieRules
{
    public const string ZombieCars = "nfmm/drmonster,nfmm/king,nfmm/policecops";
    public const string SurvivorCars = "nfmm/formula7,nfmm/nimi,nfmm/2000tornados,nfmm/lescrab";
    public const int Zombie = 1;
}

[UsedImplicitly]
public class ZombieServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    public override int DurationSeconds => Option("minutes", 5, 1, 15) * 60;

    public override void OnPrepare()
    {
        var first = Racers.Length > 1 ? PickRandom(_ => true) : null;

        foreach (var racer in Racers)
        {
            // A wasted survivor is given a zombie's car long before this is over.
            racer.RespawnSeconds = 3;
            if (racer == first)
                Infect(racer);
            else
                Assign(
                    racer,
                    GamemodeCars.Pick(ZombieRules.SurvivorCars, racer.Info.CarName),
                    new CarModifiers(Strength: 0.5f),
                    repaired: true
                );
        }
    }

    private void Infect(MatchRacer racer)
        => Assign(
            racer,
            GamemodeCars.Pick(ZombieRules.ZombieCars, racer.Info.CarName),
            new CarModifiers(Health: 2, Strength: 1.5f, FullPower: true),
            ZombieRules.Zombie,
            new Color3(90, 170, 40),
            repaired: true
        );

    private static bool IsZombie(MatchRacer racer) => racer.Role == ZombieRules.Zombie;

    public override void OnStart()
    {
        if (Racers.FirstOrDefault(IsZombie) is { } zombie)
            Notice(
                $"{zombie.Name} is a zombie. Stay away!",
                HudMessageKind.Danger,
                5,
                zombie,
                "You are the zombie. Waste them to infect them!",
                alarm: true
            );
    }

    public override void OnWasted(MatchRacer victim, MatchRacer? killer, int[] damageBy)
    {
        if (IsZombie(victim))
            return;
        if (killer is not null && IsZombie(killer))
            killer.Score++;
        Infect(victim);
        Notice(
            $"{victim.Name} is a zombie now!",
            HudMessageKind.Warning,
            racer: victim,
            ownText: "You are a zombie now. Waste the survivors!"
        );
    }

    public override void OnTick()
    {
        var left = StillIn();

        if (left.Length < 2 || !left.All(IsZombie))
            return;
        var best = Ranked()[0];
        EndMatch(new[] { best }, $"The zombies got everyone! {best.Name} infected the most.");
    }

    public override void OnLeft(MatchRacer racer)
    {
        // The last zombie left, so the plague needs a new one.
        if (!StillIn().Any(IsZombie) && PickRandom(other => !other.Out) is { } next)
            Infect(next);
    }

    public override void OnTimeUp()
    {
        var survivors = StillIn().Where(racer => !IsZombie(racer)).ToArray();
        EndMatch(
            survivors,
            survivors.Length == 1 ? $"{survivors[0].Name} survived!" : $"{survivors.Length} players survived!"
        );
    }

    public override int Compare(MatchRacer first, MatchRacer second)
        => IsZombie(first) != IsZombie(second) ? IsZombie(first) ? 1 : -1 : second.Score.CompareTo(first.Score);
}

[UsedImplicitly]
public class ZombieGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool ShowsClock => true;

    private bool IsZombie(int slot) => RoleOf(slot) == ZombieRules.Zombie;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => IsZombie(player.Index) ? BotObjective.Attack : BotObjective.Race;

    public override bool BotMayAttack(ClientSidePlayer player, ClientSidePlayer target) => !IsZombie(target.Index);

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[]
    {
        Readout(
            "YOU ARE",
            () => ClientPlayer is not { } player ? "WATCHING" : IsZombie(
                player
                    .Index
            ) ? "A ZOMBIE" : "A SURVIVOR"
        ),
        Readout(
            "SURVIVORS",
            () => $"{Players.Count(player => !IsZombie(player.Index) && StateOf(player.Index) is { Out: false })}"
        )
    };
}
