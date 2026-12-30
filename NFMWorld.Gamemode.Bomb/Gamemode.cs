using JetBrains.Annotations;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Util;

[assembly: Gamemode(
    Name = "Pass the Bomb",
    Description = "Hit another car to pass the bomb on. Whoever holds it when it goes off is out, until one player is left."
)]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "fuse", Type = typeof(int), Label = "Fuse (seconds)", Description =
    "How long until the bomb goes off.")]
[assembly: GamemodeConfigPropertyOption("fuse", Label = "30", Value = "30")]
[assembly: GamemodeConfigPropertyOption("fuse", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("fuse", Label = "60", Value = "60")]
[assembly: GamemodeConfigProperty(Name = "headstart", Type = typeof(int), Label = "Head start (seconds)", Description =
    "How long whoever is handed a new bomb is held, so the others can get away.")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "5", Value = "5")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "3", Value = "3")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "10", Value = "10")]
[assembly: GamemodeConfigPropertyOption("headstart", Label = "0", Value = "0")]

namespace NFMWorld.Gamemode.Bomb;

[UsedImplicitly]
public class BombServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    private static readonly CarModifiers Car = new(Invulnerable: true);

    private int _nextBombAt;
    private int _passedAt;

    public override void OnPrepare()
    {
        _nextBombAt = 0;
        _passedAt = 0;

        foreach (var racer in Racers)
        {
            SetModifiers(racer, Car);
            // Only water gets through to an invulnerable car.
            racer.RespawnSeconds = 3;
        }
    }

    public override void OnTick()
    {
        if (Focus < 0)
        {
            if (Tick >= _nextBombAt)
                HandOut();

            return;
        }

        if (!TakeBurntFuse())
            return;

        var victim = Racers[Focus];
        Eliminate(victim);
        _nextBombAt = Tick + 3 * TicksInSecond;
        Notice($"The bomb got {victim.Name}!", HudMessageKind.Danger, racer: victim, ownText: "Boom! You are out!");
    }

    private void HandOut()
    {
        if (StillIn().Length < 2 || PickRandom(racer => !racer.Out) is not { } carrier)
            return;
        SetFocus(carrier);
        Announce(carrier);
        Hold(new[] { carrier }, Option("headstart", 5, 0, 10));
        if (!Holding)
            LightFuse();
    }

    // The fuse waits for the head start, or the carrier would lose part of it.
    private void LightFuse() => SetFuse(Option("fuse", 30, 10, 60));

    public override void OnReleased()
    {
        LightFuse();
        Notice("The bomb is ticking!", HudMessageKind.Warning, alarm: true);
    }

    public override void OnContact(MatchRacer first, MatchRacer second)
    {
        // Cars stay in touch for a moment, which must not throw the bomb back and forth.
        if (Holding || first.Slot != Focus && second.Slot != Focus || Tick - _passedAt < TicksInSecond)
            return;
        var receiver = first.Slot == Focus ? second : first;
        _passedAt = Tick;
        SetFocus(receiver);
        Announce(receiver);
    }

    private void Announce(MatchRacer carrier)
        => Notice(
            $"{carrier.Name} has the bomb!",
            HudMessageKind.Warning,
            racer: carrier,
            ownText: "You have the bomb! Hit someone!",
            alarm: true
        );

    public override void OnLeft(MatchRacer racer)
    {
        if (Focus < 0)
            SetFuse(0);
    }
}

[UsedImplicitly]
public class BombGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    private static readonly Color3 Red = new(255, 40, 30);

    // The wreck keeps it, because it is what makes the car explode.
    public override Color3? HighlightFor(int slot)
        => State?.Focus == slot || StateOf(slot) is { Out: true } ? Red : null;

    public override bool ShowsScores => false;

    public override bool ReportsContact(int first, int second)
        => State is { Focus: >= 0 } state && (state.Focus == first || state.Focus == second);

    public override BotObjective BotObjectiveFor(ClientSidePlayer player)
        => State?.Focus == player.Index ? BotObjective.Attack : BotObjective.Race;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets() => [
        Readout("BOMB", () => State is not { Focus: >= 0 } state ? "-"
            : state.Focus == ClientPlayer?.Index ? "YOU!" : NameOf(state.Focus)),
        Readout("GOES OFF IN", () => State is { FuseSeconds: >= 0 } state ? $"{state.FuseSeconds} s" : "-"),
        HeadStartReadout()
    ];
}
