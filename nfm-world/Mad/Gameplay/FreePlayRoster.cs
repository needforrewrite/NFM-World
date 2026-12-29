using NFMWorldLibrary;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Gameplay;

/// <summary>
/// The free-play roster: the player's car, optionally plus up to six AI cars drawn from the
/// installed NFMM collection. Shared by the main menu's free play and the stage and model
/// editors' test drives.
/// </summary>
public static class FreePlayRoster
{
    public const int MaxOpponents = 6;

    public static ClientSidePlayerInfo[] Create(
        string playerCar,
        bool withOpponents = true,
        bool rocket = false,
        int opponentCount = MaxOpponents
    )
    {
        var count = withOpponents && !rocket ? Math.Clamp(opponentCount, 0, MaxOpponents) : 0;
        var opponentCars = count > 0
            ? BackendGameSparker.cars[Collection.NFMM]
                .Where(car => !string.Equals(car.FileName, playerCar, StringComparison.OrdinalIgnoreCase))
                .DistinctBy(car => car.FileName, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];

        System.Random.Shared.Shuffle(opponentCars);

        var players = new ClientSidePlayerInfo[1 + Math.Min(count, opponentCars.Length)];
        players[0] = Player(playerCar);

        for (var i = 1; i < players.Length; i++)
            players[i] = Bot(opponentCars[i - 1].FileName, DisplayName(opponentCars[i - 1]));

        return players;
    }

    public static ClientSidePlayerInfo Player(string car) => new()
    {
        CarName = car,
        CarColors = CarPaint.SavedColors(car),
        Cosmetics = CarCosmeticsStore.Get(car),
        Wheels = CarWheels.Get(car),
        IsClientPlayer = true,
        PlayerName = "MadPlayer",
        Color = default,
        IsBot = false
    };

    public static ClientSidePlayerInfo Bot(string carId, string? name, AiSpec? ai = null) => new()
    {
        Ai = ai,
        CarName = carId,
        IsClientPlayer = false,
        PlayerName = name ?? (BackendGameSparker.GetCar(carId).Rad is { } car ? DisplayName(car) : carId),
        Color = default,
        IsBot = true
    };

    private static string DisplayName(Rad3d car)
        => string.IsNullOrWhiteSpace(car.Stats.Name) ? car.FileName : car.Stats.Name;
}
