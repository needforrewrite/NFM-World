using FixedMathSharp;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    /// <summary>Below this the bot stops hunting and looks for a ramp.</summary>
    private static readonly fix64 WastingPowerLow = (fix64)75;

    /// <summary>Above this it ignores ramps and keeps hunting.</summary>
    private static readonly fix64 WastingPowerHigh = (fix64)90;

    /// <summary>A ramp within 100 world units counts as reached.</summary>
    private static readonly fix64 WastingRampReached = (fix64)100;

    private bool? _wasting;

    /// <summary>Deathmatch, or PvP explicitly configured as a wasting-only race.</summary>
    private bool WastingMode
    {
        get
        {
            if (_wasting is { } cached)
                return cached;

            var wasting = GamemodeId switch
            {
                "nfmm/deathmatch" => true,
                "nfmm/pvp" => IsWastingPvp(),
                _ => false
            };
            _wasting = wasting;

            return wasting;
        }
    }

    private bool IsWastingPvp()
    {
        var constraint = RaceConstraint.From(GamemodeConfig);

        return !constraint.Racing && constraint.Wasting;
    }

    /// <summary>The physically nearest ramp or halfpipe, in any direction.</summary>
    /// <param name="randomize">Pick randomly among the three closest during the opening run.</param>
    private int NearestRamp(BackendCar car, bool randomize = false)
    {
        var path = Path;

        if (path.Count == 0)
            return -1;

        var candidates = new List<(int Index, fix64 Score)>();

        for (var i = 0; i < path.Count; i++)
        {
            if (path.InFixBlock(i) || path.Typ(i) is not (TrackPath.Ramp or TrackPath.Halfpipe))
                continue;
            if (i == _driver.RampCooldownIndex && _driver.RampCooldown > 0)
                continue;

            var approach = path.Count > 1 ? path.Advance(i, -1) : i;
            var route = !path.Detached(i) && _driver.PathIndex >= 0
                ? path.ForwardDistance(_driver.PathIndex, approach)
                : 0;
            var distance = Distance10(car.Position.X, car.Position.Z, path.X(i), path.Z(i));
            var size = 1 + Math.Max(0, path.Radius(i));

            // Route distance dominates for path ramps: a ramp that is merely closer in a
            // straight line is useless if its drivable approach is most of a lap away.
            // Detached middle-section ramps have no path route, so score them physically.
            candidates.Add((i, ((fix64)route * (fix64)100) + (distance / (fix64)size)));
        }

        if (candidates.Count == 0)
            return -1;

        candidates.Sort(static (a, b) => a.Score.CompareTo(b.Score));

        if (!randomize || candidates.Count == 1)
            return candidates[0].Index;

        var pick = Math.Min(3, candidates.Count);
        var index = Math.Min(pick - 1, (int)FixedMath.Floor(Sim() * (fix64)pick));

        return candidates[index].Index;
    }

    private bool RampApproachReached(BackendCar car, int approach)
        => DistanceSquared10(
            car.Position.X,
            car.Position.Z,
            Path.X(approach),
            Path.Z(approach)
        )
           < (fix64)2_500;

    private bool RampReached(BackendCar car, int ramp)
        => DistanceSquared10(
            car.Position.X,
            car.Position.Z,
            Path.X(ramp),
            Path.Z(ramp)
        )
           < WastingRampReached;
}
