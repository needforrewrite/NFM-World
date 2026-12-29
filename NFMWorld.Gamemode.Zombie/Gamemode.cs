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
[assembly: GamemodeConfigProperty(Name = "headstart", Type = typeof(int), Label = "Survivor head start (seconds)", Description =
    "How long the zombies are held at the start.")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "3", Value = "3")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "0", Value = "0")]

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
    private int _holdEndsAt = -1;
    private int _heldShown;
    private MatchRacer[] _held = [];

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
        var headStart = Option("headstart", 5, 0, 10);
        _held = [.. Racers.Where(IsZombie)];

        if (headStart > 0 && _held.Length > 0)
        {
            _holdEndsAt = Tick + headStart * TicksInSecond;
            _heldShown = headStart;
            foreach (var racer in _held)
                Hold(racer, headStart);
        }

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

    private void TickHold()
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
        Notice("The zombies are loose!", HudMessageKind.Warning, alarm: true);
    }

    public override void OnTick()
    {
        TickHold();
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
    private static readonly HudTeam Zombies = new("Zombies", new Color3(120, 210, 60), "Zombie");
    private static readonly HudTeam Survivors = new("Survivors", new Color3(70, 150, 255), "Survivor");

    public override bool ShowsClock => true;

    public override HudTeam? TeamFor(ClientSidePlayer player) => IsZombie(player.Index) ? Zombies : Survivors;

    private bool IsZombie(int slot) => RoleOf(slot) == ZombieRules.Zombie;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => IsZombie(player.Index) ? BotObjective.Attack : BotObjective.Flee;

    public override bool BotMayAttack(ClientSidePlayer player, ClientSidePlayer target)
        => IsZombie(player.Index) && !IsZombie(target.Index);

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[]
    {
        OwnReadout(
            "YOU ARE",
            () => ClientPlayer is not { } player ? "WATCHING" : IsZombie(
                player
                    .Index
            ) ? "A ZOMBIE" : "A SURVIVOR"
        ),
        CountReadout(Survivors),
        CountReadout(Zombies),
        Readout(
            "HEAD START",
            () => State is { } state && state.Racers.Any(racer => racer.HeldSeconds > 0)
                ? $"{state.Racers.Max(racer => racer.HeldSeconds)} s"
                : "-"
        )
    };
}
