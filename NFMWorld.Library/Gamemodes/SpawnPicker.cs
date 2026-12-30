using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;

namespace NFMWorldLibrary.Gamemodes;

[PluginVisible(Visible.IncludingAllMembersOfType)]
public static class SpawnPicker
{
    /// <summary>
    /// A random grid slot with room for the car, or the one farthest from everybody when all are taken.
    /// </summary>
    public static StartTransform Pick(BackendStage stage, IReadOnlyList<ClientSidePlayer> players, BackendCar respawning)
    {
        var slots = Math.Max(1, players.Count);
        var offset = System.Random.Shared.Next(slots);
        var fallback = stage.GetStartTransform(offset, slots);
        var fallbackDistance = -1d;

        for (var i = 0; i < slots; i++)
        {
            var start = stage.GetStartTransform((offset + i) % slots, slots);
            var nearest = double.MaxValue;
            var clearance = 0d;

            foreach (var player in players)
            {
                if (player.Car is not { } other
                    || ReferenceEquals(other, respawning)
                    || other.Wasted
                    || other.HasLeftRace)
                    continue;

                var dx = (double)start.Position.X - (double)other.Position.X;
                var dz = (double)start.Position.Z - (double)other.Position.Z;
                nearest = Math.Min(nearest, dx * dx + dz * dz);

                var required = respawning.MaxRadius + other.MaxRadius + 250;
                clearance = Math.Max(clearance, required * required);
            }

            if (nearest >= clearance)
                return start;

            if (nearest > fallbackDistance)
            {
                fallbackDistance = nearest;
                fallback = start;
            }
        }

        return fallback;
    }
}
