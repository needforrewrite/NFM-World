using JetBrains.Annotations;
using NFMWorld.Gamemode.Juggernaut;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Juggernaut",
    Description = "One player is a nearly unstoppable wrecking machine. Team up to waste it: whoever did the most damage takes over. The longest reign wins."
)]

[assembly: GamemodeCarRole("Juggernaut", Cars = JuggernautRules.Cars, Description = "10x health, full power")]
[assembly: GamemodeCarRole("Everyone else", Description = "3x damage, back in 5 seconds")]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "minutes", Type = typeof(int), Label = "Time limit (minutes)", Description =
    "How long the match runs.")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "1", Value = "1")]
[assembly: GamemodeConfigPropertyOption("minutes", Label = "30", Value = "30")]

namespace NFMWorld.Gamemode.Juggernaut;

internal static class JuggernautRules
{
    public const string Cars = "nfmm/king,nfmm/drmonster,nfmm/masheen";
    public static readonly Color3 Gold = new(255, 190, 20);
    public static readonly CarModifiers Challenger = new(Strength: 3);
}

[UsedImplicitly]
public class JuggernautServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    private int[] _reign = Array.Empty<int>();

    public override int DurationSeconds => Option("minutes", 5, 1, 30) * 60;

    public override void OnPrepare()
    {
        _reign = new int[Racers.Length];

        foreach (var racer in Racers)
        {
            racer.RespawnSeconds = 5;
            SetModifiers(racer, JuggernautRules.Challenger);
        }

        if (PickRandom(_ => true) is { } first)
            Crown(first);
    }

    private void Crown(MatchRacer racer)
    {
        Assign(
            racer,
            GamemodeCars.Pick(JuggernautRules.Cars, racer.Info.CarName),
            new CarModifiers(Health: 10, FullPower: true),
            role: 1,
            JuggernautRules.Gold,
            repaired: true
        );
        SetFocus(racer);
    }

    public override void OnStart()
    {
        if (Focus >= 0)
            Announce(Racers[Focus]);
    }

    private void Announce(MatchRacer racer)
        => Notice(
            $"{racer.Name} is the juggernaut!",
            HudMessageKind.Danger,
            4,
            racer,
            "You are the juggernaut. Hold on to it!",
            alarm: true
        );

    public override void OnTick()
    {
        if (Focus < 0)
            return;
        var racer = Racers[Focus];
        var seconds = ++_reign[Focus] / TicksInSecond;

        if (racer.Score == seconds)
            return;
        racer.Score = seconds;
        Changed();
    }

    public override void OnWasted(MatchRacer victim, MatchRacer? killer, int[] damageBy)
    {
        if (victim.Slot != Focus)
            return;

        MatchRacer? heir = null;

        for (var slot = 0; slot < damageBy.Length; slot++)
            if (slot != victim.Slot
                && !Racers[slot].Out
                && damageBy[slot] > 0
                && (heir is null || damageBy[slot] > damageBy[heir.Slot]))
                heir = Racers[slot];

        // It can also drown or wreck itself.
        heir ??= killer is { Out: false } ? killer : PickRandom(racer => !racer.Out && racer != victim);

        if (heir is null)
            return;
        // Back to their own car, still a wreck until the respawn.
        Assign(victim, victim.Info.CarName, JuggernautRules.Challenger);
        Crown(heir);
        Announce(heir);
    }

    public override void OnLeft(MatchRacer racer)
    {
        if (Focus >= 0 || PickRandom(other => !other.Out) is not { } next)
            return;
        Crown(next);
        Announce(next);
    }

    public override void OnTimeUp()
    {
        var best = Ranked()[0];
        EndMatch(new[] { best }, $"{best.Name} was the juggernaut for {MatchGamemode.Clock(best.Score)}!");
    }
}

[UsedImplicitly]
public class JuggernautGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    private static readonly HudTeam Juggernaut = new("Juggernaut", JuggernautRules.Gold);

    public override bool ShowsClock => true;

    public override HudTeam? TeamFor(ClientSidePlayer player) => State?.Focus == player.Index ? Juggernaut : null;

    public override Color3? HighlightFor(int slot) => State?.Focus == slot ? JuggernautRules.Gold : null;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => State?.Focus == player.Index ? BotObjective.Flee : BotObjective.Attack;

    public override bool BotMayAttack(ClientSidePlayer player, ClientSidePlayer target)
        => State?.Focus == player.Index || State?.Focus == target.Index;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[]
    {
        Readout("JUGGERNAUT", () => State is not { Focus: >= 0 } state ? "-"
            : state.Focus == ClientPlayer?.Index ? "YOU!" : NameOf(state.Focus), () => JuggernautRules.Gold),
        Readout("YOUR REIGN", () => Clock(Own?.Score ?? 0))
    };
}
