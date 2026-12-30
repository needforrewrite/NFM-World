using JetBrains.Annotations;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Undead Uprising",
    Description = "Wasted cars don't die: they drive on, on fire, silent, unseen on the minimap and impossible to lock on. When one living car remains, the undead fall and the survivor wins."
)]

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
    public override bool EndsWithLastStanding => false;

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

    private void CheckEnd()
    {
        if (Phase != MatchPhase.InProgress || Racers.Length < 2)
            return;
        var living = Racers.Where(racer => !racer.Out && !IsUndead(racer)).ToArray();

        if (living.Length > 1)
            return;
        foreach (var undead in Racers.Where(racer => !racer.Out && IsUndead(racer)))
            Eliminate(undead);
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

    public override bool ShowsScores => false;

    public override bool FixHoopsEnabled => false;

    public override bool IsUndead(int slot) => RoleOf(slot) == UndeadRules.Undead;

    public override HudTeam? TeamFor(ClientSidePlayer player) => IsUndead(player.Index) ? Undead : Living;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => IsUndead(player.Index) ? BotObjective.Attack : BotObjective.Flee;

    public override bool BotMayAttack(ClientSidePlayer player, ClientSidePlayer target)
        => IsUndead(player.Index) && !IsUndead(target.Index);

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => new[]
    {
        OwnReadout(
            "YOU ARE",
            () => ClientPlayer is not { } player ? "WATCHING" : IsUndead(player.Index) ? "UNDEAD" : "LIVING"
        ),
        CountReadout(Living),
        CountReadout(Undead)
    };
}
