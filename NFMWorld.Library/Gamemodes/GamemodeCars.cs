using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>A shipped car and how well it races against the rest of its pool, 0 to 1.</summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public readonly record struct RatedCar(string Id, float Rating);

/// <summary>
/// The car pools a gamemode hands out from. A pool is <see cref="Any"/>, the id of a built-in car
/// restriction such as <c>nfmm-c</c>, or shipped car ids separated by commas. Only shipped cars can be
/// handed out: nothing downloads another car once a race has started.
/// </summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public static class GamemodeCars
{
    /// <summary>The player's own car, whatever it is.</summary>
    public const string Any = "any";

    /// <summary>The ids in a pool, or none for <see cref="Any"/>.</summary>
    public static string[] Pool(string pool) => [.. Models(pool).Select(car => car.FileName)];

    /// <summary>The player's own car when the pool has it, otherwise a random one from the pool.</summary>
    public static string Pick(string pool, string ownCar)
    {
        var cars = Pool(pool);

        return cars.Length == 0 || cars.Contains(ownCar, StringComparer.OrdinalIgnoreCase)
            ? ownCar
            : cars[System.Random.Shared.Next(cars.Length)];
    }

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
        if (pool == Any || !BackendGameSparker.cars.TryGetValue(Collection.NFMM, out var cars))
            return [];

        var restriction = MultiplayerCarRestriction.Options.FirstOrDefault(option => option.Id == pool);
        var ids = pool.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return
        [
            .. cars.Where(car => car is not null
                                 && BackendCar.IsDrivable(car)
                                 && (restriction?.Allows(car.FileName)
                                     ?? ids.Contains(car.FileName, StringComparer.OrdinalIgnoreCase))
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
