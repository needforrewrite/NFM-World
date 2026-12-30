using FixedMathSharp;
using JetBrains.Annotations;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.AI;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Plugins;

[assembly: Ai(Name = "Classic", Description = "The original game's computer driver.")]

namespace NFMWorld.Ai.Classic;

[UsedImplicitly]
public sealed partial class ClassicAi(ClientSidePlayer player, string aiId, BaseClientGamemode gamemode)
    : PluginAi(player, aiId, gamemode)
{
    private readonly DriverState _driver = new();
    private DeterministicRandom _random = new(0x5EED_0000_0000_0001UL);
    private int _tickCounter;
    private bool _settled;
    private bool _originalTick;

    private fix64 Sim() => _random.NextFixed6401();

    private static fix64 DistanceSquared10(fix64 x1, fix64 z1, fix64 x2, fix64 z2)
    {
        var dx = (x1 - x2) / (fix64)10;
        var dz = (z1 - z2) / (fix64)10;

        return (dx * dx) + (dz * dz);
    }

    private static fix64 Heading(BackendCar car)
    {
        var heading = car.Rotation.Xz.Degrees;
        if (car.Control.Zyinv)
            heading += (fix64)180;

        return Normalize(heading);
    }

    private static fix64 Normalize(fix64 degrees)
    {
        while (degrees < (fix64)(-180))
            degrees += (fix64)360;
        while (degrees > (fix64)180)
            degrees -= (fix64)360;

        return degrees;
    }

    private static fix64 Direction(fix64 dx, fix64 dz)
        => FixedMath.Atan2(dz, dx) * ((fix64)180 / fix64.Pi);

    private static int HeadingTo(BackendCar car, fix64 x, fix64 z)
        => (int)FixedMath.Floor(Direction(x - car.Position.X, z - car.Position.Z) - (fix64)90);

    private BackendCar RivalCar(BackendCar car)
    {
        for (var i = 0; i < Players.Count; i++)
        {
            var candidate = Players[i];

            if (!candidate.Info.IsBot && !candidate.IsFake && candidate.Car is { } rivalCar)
                return rivalCar;
        }

        return car;
    }

    private int RacersWithCars()
    {
        var count = 0;
        for (var i = 0; i < Players.Count; i++)
            if (Players[i].Car is { })
                count++;

        return count;
    }
}
