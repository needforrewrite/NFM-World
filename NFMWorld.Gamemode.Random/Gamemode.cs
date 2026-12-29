using JetBrains.Annotations;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Gamemodes.Match;
using NFMWorldLibrary.Hud;

[assembly: Gamemode(
    Name = "Random Races",
    Description = "Everyone starts in the same car and gets another one at every checkpoint. The draw keeps the race close.",
    PicksCars = true
)]

[assembly: GamemodeCarRole("Everyone", Cars = "nfmm", Description = "Drawn at random. Car restrictions narrow down the draw")]

// The menus take any number between the smallest and largest option.
[assembly: GamemodeConfigProperty(Name = "laps", Type = typeof(int), Label = "Laps (0 = stage default)", Description =
    "Laps to finish.")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "0", Value = "0")]
[assembly: GamemodeConfigPropertyOption("laps", Label = "20", Value = "20")]

namespace NFMWorld.Gamemode.Random;

[UsedImplicitly]
public class RandomServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchServerGamemode(parameters, context, gamemodeId, config)
{
    /// <summary>How much better a car the last place may hope for than the first.</summary>
    private const float CatchUp = 0.3f;

    /// <summary>Drawing from the few best matches keeps it a surprise.</summary>
    private const int Choices = 4;

    private RatedCar[] _cars = Array.Empty<RatedCar>();
    private float[] _ratings = Array.Empty<float>();
    private int[] _drawn = Array.Empty<int>();

    public override bool Racing => true;
    public override int Laps => Option("laps", 0, 1, 20) is > 0 and var laps ? laps : base.Laps;

    public override void OnPrepare()
    {
        _cars = GamemodeCars.Rated(Option("car_pool") ?? Option("car_restriction") ?? "nfmm");
        if (_cars.Length < 2)
            _cars = GamemodeCars.Rated("nfmm");
        _ratings = new float[Racers.Length];
        _drawn = new int[Racers.Length];
        foreach (var racer in Racers)
            racer.RespawnSeconds = 3;

        if (_cars.Length == 0)
            return;
        var first = _cars[System.Random.Shared.Next(_cars.Length)];
        foreach (var racer in Racers)
            Give(racer, first);
    }

    private void Give(MatchRacer racer, RatedCar car)
    {
        _ratings[racer.Slot] += car.Rating;
        _drawn[racer.Slot]++;
        Assign(racer, car.Id);
    }

    public override void OnCheckpoint(MatchRacer racer, bool lapCompleted)
    {
        if (_cars.Length < 2 || racer.Lap >= Laps)
            return;

        var left = StillIn();
        var average = left.Average(other => _ratings[other.Slot] / _drawn[other.Slot]);
        // The car that brings this player's average to everyone's, a little better from further back.
        var place = Array.IndexOf(Ranked(), racer);
        var catchUp = left.Length < 2 ? 0 : CatchUp * (place / (float)(left.Length - 1) - 0.5f);
        var wanted = average * (_drawn[racer.Slot] + 1) - _ratings[racer.Slot] + catchUp;
        var choices = _cars.Where(car => car.Id != racer.Car)
            .OrderBy(car => Math.Abs(car.Rating - wanted))
            .Take(Choices)
            .ToArray();
        Give(racer, choices[System.Random.Shared.Next(choices.Length)]);
    }
}

[UsedImplicitly]
public class RandomGamemode(
    ClientGamemodeParameters parameters,
    IGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
) : MatchGamemode(parameters, context, gamemodeId, config)
{
    public override bool Racing => true;

    public override BotObjective BotObjectiveFor(ClientSidePlayer player) => BotObjective.Race;

    public override IEnumerable<GamemodeHudWidget> BuildWidgets()
        => new[] { Readout("YOUR CAR", () => ClientPlayer?.Car?.Stats.Name ?? "") };
}
