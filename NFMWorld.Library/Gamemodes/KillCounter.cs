using NFMWorldLibrary.Backend;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>Counts the opponents one car wastes in a locally simulated race.</summary>
public sealed class KillCounter
{
    private readonly HashSet<BackendCar> _wasted = [];

    public int Kills { get; private set; }

    public void Reset()
    {
        _wasted.Clear();
        Kills = 0;
    }

    public void Tick(IEnumerable<ClientSidePlayer> players, BackendCar car)
    {
        foreach (var player in players)
        {
            if (player.Car is not { } other || other == car)
                continue;
            if (!other.Wasted)
                _wasted.Remove(other);
            else if (_wasted.Add(other) && other.CarPhysics.LastDamageFrom == car.CarPhysics.Im)
                Kills++;
        }
    }
}
