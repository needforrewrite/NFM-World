using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;

namespace NFMWorldLibrary.Helpers;

/// <summary>
/// Resolves which opponent a lock key picks. Shared by the HUD's arrow and the spectate camera
/// so a locked car is the same car in both, and a wasted car is never one of them.
/// </summary>
public static class LockTargetHelper
{
    /// <summary>
    /// The live opponent at <paramref name="lockIndex"/> (a player index), or null when that
    /// index is unset, absent, or holds a wasted car.
    /// </summary>
    public static BackendCar? LockedCar(ClientSidePlayer[] opponents, int lockIndex)
    {
        if (lockIndex < 0)
            return null;

        foreach (var player in opponents)
        {
            if (player.Index != lockIndex)
                continue;

            return player.Car is { Wasted: false, Undead: false } car ? car : null;
        }

        return null;
    }

    /// <summary>The live car closest to <paramref name="from"/>, never that car itself.</summary>
    public static BackendCar? NearestCar(ClientSidePlayer[] players, BackendCar from)
    {
        BackendCar? best = null;
        var nearest = double.PositiveInfinity;

        foreach (var player in players)
        {
            if (player.Car is not { Wasted: false, Undead: false } car || ReferenceEquals(car, from))
                continue;
            var dx = (double)(car.Position.X - from.Position.X);
            var dz = (double)(car.Position.Z - from.Position.Z);
            var distance = dx * dx + dz * dz;

            if (distance >= nearest)
                continue;
            nearest = distance;
            best = car;
        }

        return best;
    }
}
