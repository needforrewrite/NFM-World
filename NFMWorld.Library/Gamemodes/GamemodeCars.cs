using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>A car and how well it races against the rest of its pool, 0 to 1.</summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public readonly record struct RatedCar(string Id, float Rating);

/// <summary>
/// The car pools a gamemode hands out from. A pool is <see cref="Any"/>, the id of a built-in car
/// restriction such as <c>nfmm-c</c>, or car ids separated by commas.
/// </summary>
/// <remarks>
/// Archive cars match a pool by their stats: top speed, acceleration, toughness and hitting power.
/// Only cars that were downloaded before the race can be handed out (<see cref="CarPoolRule"/>).
/// </remarks>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public static class GamemodeCars
{
    /// <summary>The player's own car, whatever it is.</summary>
    public const string Any = "any";

    /// <summary>
    /// How far a car's stats may be from a pool's, in standard deviations. No shipped car outside the
    /// hunters' pool passes for a hunter at this distance.
    /// </summary>
    private const double Alike = 0.5;

    /// <summary>A list always offers this many cars for a pool, however different they are.</summary>
    private const int LeastChoices = 3;

    /// <summary>The ids in a pool, or none for <see cref="Any"/>.</summary>
    public static string[] Pool(string pool) => [.. Models(pool).Select(car => car.FileName)];

    /// <summary>
    /// The player's own car when it is in the pool or is an archive car with similar stats, otherwise a
    /// random one from the pool.
    /// </summary>
    /// <param name="offered">Car ids to choose from instead, by how similar they are to the pool's cars.</param>
    public static string Pick(string pool, string ownCar, string? offered = null)
    {
        var examples = Models(pool);

        if (examples.Length == 0)
            return ownCar;

        var cars = offered is null ? [] : Models(offered);

        if (cars.Length > 0)
            cars = MostAlike(cars, examples);
        else if (Suits(pool, ownCar, Find(ownCar)))
            return ownCar;
        else
            cars = examples;

        return cars.Any(car => string.Equals(car.FileName, ownCar, StringComparison.OrdinalIgnoreCase))
            ? ownCar
            : cars[System.Random.Shared.Next(cars.Length)].FileName;
    }

    /// <summary>Whether <see cref="Pick"/> lets a player keep this car when the game has no car list.</summary>
    internal static bool Suits(string pool, string id, Rad3d? car)
    {
        var examples = Models(pool);

        return examples.Length == 0
               || examples.Any(example => string.Equals(example.FileName, id, StringComparison.OrdinalIgnoreCase))
               || car is not null && RadpackReader.IsArchiveId(id) && IsAlike(car, examples);
    }

    /// <summary>The cars of a list that suit one of the pools.</summary>
    internal static IEnumerable<Rad3d> Suiting(IEnumerable<string> pools, Rad3d[] list)
        => list.Length == 0
            ? []
            : pools.Select(Models).SelectMany(examples => examples.Length == 0 ? list : MostAlike(list, examples)).Distinct();

    public static RatedCar[] Rated(string pool)
    {
        var cars = Models(pool == Any ? "nfmm" : pool);

        if (cars.Length == 0)
            return [];

        var speed = Range(cars, stats => stats.Swits.Z);
        var acceleration = Range(cars, Acceleration);
        var toughness = Range(cars, Toughness);
        var endurance = Range(cars, stats => Math.Log(Math.Max(1, stats.Powerloss)));
        var stunts = Range(cars, stats => Math.Min((double)stats.Airs, 1.3));

        return
        [
            .. cars.Select(car => new RatedCar(
                    car.FileName,
                    (float)(speed(car.Stats) * 0.4
                            + acceleration(car.Stats) * 0.25
                            + toughness(car.Stats) * 0.15
                            + endurance(car.Stats) * 0.1
                            + stunts(car.Stats) * 0.1)
                )
            )
        ];
    }

    /// <summary>The pool as the menus describe it.</summary>
    public static string Describe(string pool)
        => pool == Any
            ? "Your own car"
            : MultiplayerCarRestriction.Options.FirstOrDefault(option => option.Id == pool)?.Label
              ?? string.Join(", ", Models(pool).Select(car => car.Stats.Name));

    private static Rad3d[] Models(string pool)
    {
        if (pool == Any)
            return [];

        if (MultiplayerCarRestriction.Options.FirstOrDefault(option => option.Id == pool) is { } restriction)
            return [.. Shipped().Where(car => restriction.Allows(car.FileName))];

        return
        [
            .. pool.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(Find)
            .OfType<Rad3d>()
        ];
    }

    private static IEnumerable<Rad3d> Shipped()
        => BackendGameSparker.cars.TryGetValue(Collection.NFMM, out var cars)
            ? cars.Where(car => car is not null && BackendCar.IsDrivable(car))
            : [];

    /// <summary>A shipped or already downloaded car; never waits for the network.</summary>
    private static Rad3d? Find(string id)
    {
        var car = BackendGameSparker.FindLoadedCar(id)
                  ?? (RadpackReader.IsArchiveId(id) && ContentCache.IsPrepared(id) ? BackendGameSparker.GetCar(id).Rad : null);

        return car is not null && BackendCar.IsDrivable(car) ? car : null;
    }

    private static bool IsAlike(Rad3d car, Rad3d[] examples)
    {
        var profile = Profile([.. Shipped()]);

        return Distance(profile(car), [.. examples.Select(profile)]) <= Alike;
    }

    // Both sides are measured against their own field, so a list of much faster cars still has its slow ones.
    private static Rad3d[] MostAlike(Rad3d[] cars, Rad3d[] examples)
    {
        var profile = Profile(cars);
        var targets = examples.Select(Profile([.. Shipped()])).ToArray();

        return
        [
            .. cars.Select(car => (Car: car, Distance: Distance(profile(car), targets)))
            .OrderBy(match => match.Distance)
            .Where((match, index) => index < LeastChoices || match.Distance <= Alike)
            .Select(match => match.Car)
        ];
    }

    private static double Distance(double[] car, double[][] targets)
        => targets.Min(target => Math.Sqrt(car.Zip(target, (a, b) => (a - b) * (a - b)).Average()));

    /// <summary>Tells how far from the average of <paramref name="field"/> each of a car's stats is.</summary>
    private static Func<Rad3d, double[]> Profile(Rad3d[] field)
    {
        Func<CarStats, double>[] traits =
            [stats => stats.Swits.Z, Acceleration, Toughness, stats => (double)stats.Moment];
        var scales = traits.Select(trait =>
            {
                var values = field.Select(car => trait(car.Stats)).ToArray();
                var mean = values.Average();

                return (Mean: mean, Deviation: Math.Sqrt(values.Average(value => (value - mean) * (value - mean))));
            }
        ).ToArray();

        return car =>
        [
            .. traits.Select((trait, index) => scales[index].Deviation > 1e-6
                ? (trait(car.Stats) - scales[index].Mean) / scales[index].Deviation
                : 0
            )
        ];
    }

    private static double Acceleration(CarStats stats)
        => (double)stats.Acelf.X + (double)stats.Acelf.Y + (double)stats.Acelf.Z;

    private static double Toughness(CarStats stats)
        => Math.Log(Math.Max(1, stats.Maxmag / Math.Max(0.01, (double)stats.Dammult)));

    private static Func<CarStats, double> Range(Rad3d[] cars, Func<CarStats, double> value)
    {
        var minimum = cars.Min(car => value(car.Stats));
        var maximum = cars.Max(car => value(car.Stats));

        return stats => maximum > minimum ? (value(stats) - minimum) / (maximum - minimum) : 0.5;
    }
}
