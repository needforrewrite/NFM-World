using JetBrains.Annotations;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Undead Uprising",
    Description = "Finish the race alive. Wasted cars drive on as undead: on fire, silent, unseen on the minimap and impossible to lock on. The first living car to finish wins, or the last one left."
)]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "laps", Type = typeof(int), Label = "Laps (0 = stage default)", Description =
    "Laps to finish.")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "20", Value = "20")]

namespace NFMWorld.Gamemode.Undead;

internal static class UndeadRules
{
    public const int Living = 0;
    public const int Undead = 1;
    public static readonly Color3 UndeadPaint = new(210, 70, 30);
}

[UsedImplicitly]
public class UndeadServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;
    public override int Laps => Option("laps", 0, 1, 20) is > 0 and var laps ? laps : base.Laps;
    public override bool EndsWithLastStanding => false;

    public override bool Races(MatchRacer racer) => !IsUndead(racer);

    private static bool IsUndead(MatchRacer racer) => racer.Role == UndeadRules.Undead;

    public override void OnWasted(MatchRacer victim, MatchRacer? killer, int[] damageBy)
    {
        // A dead car does not leave: it comes back as an undead, on fire and still driving.
        Assign(
            victim,
            victim.Car,
            victim.Modifiers,
            UndeadRules.Undead,
            victim.Paint ?? UndeadRules.UndeadPaint,
            repaired: true
        );
        CheckEnd();
    }

    public override void OnTick() => CheckEnd();

    public override void OnLeft(MatchRacer racer) => CheckEnd();

    public override void OnFinished(MatchRacer racer)
    {
        EliminateUndead();
        EndMatch(new[] { racer }, $"{racer.Name} outran the undead!");
    }

    private void EliminateUndead()
    {
        foreach (var undead in Racers.Where(racer => !racer.Out && IsUndead(racer)))
            Eliminate(undead);
    }

    private void CheckEnd()
    {
        if (Phase != MatchPhase.InProgress)
            return;
        var living = Racers.Where(racer => !racer.Out && !IsUndead(racer)).ToArray();

        // Somebody playing alone still has a race to finish.
        if (living.Length > (Racers.Length < 2 ? 0 : 1))
            return;
        EliminateUndead();
        if (living.Length == 1)
            EndMatch(living, $"{living[0].Name} outlasted the undead!");
        else
            EndMatch([], "Everyone is undead!");
    }

    public override int Compare(MatchRacer first, MatchRacer second)
        => IsUndead(first) != IsUndead(second) ? IsUndead(first) ? 1 : -1 : base.Compare(first, second);
}

[UsedImplicitly]
public class UndeadGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    private static readonly HudTeam Living = new("Living", new Color3(70, 150, 255), "Living");
    private static readonly HudTeam Undead = new("Undead", new Color3(255, 100, 40), "Undead");

    public override bool Racing => true;

    public override bool Races(int slot) => !IsUndead(slot);

    public override bool FixHoopsEnabled => false;

    public override bool IsUndead(int slot) => RoleOf(slot) == UndeadRules.Undead;

    public override HudTeam? TeamFor(ClientSidePlayer player) => IsUndead(player.Index) ? Undead : Living;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => IsUndead(player.Index) ? BotObjective.Attack : BotObjective.Flee;

    public override bool BotMayAttack(ClientSidePlayer player, ClientSidePlayer target)
        => IsUndead(player.Index) && !IsUndead(target.Index);

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => [
        OwnReadout(
            "YOU ARE",
            () => ClientPlayer is not { } player ? "WATCHING" : IsUndead(player.Index) ? "UNDEAD" : "LIVING"
        ),
        CountReadout(Living),
        CountReadout(Undead)
    ];
}
