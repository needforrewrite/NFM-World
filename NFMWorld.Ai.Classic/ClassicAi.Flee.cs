using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Navigation;

namespace NFMWorld.Ai.Classic;

// A fleeing bot drives the course: that keeps it fast and its stunts topping the power up. Leaving the course for
// open ground or a power ramp was measured worse than staying on it. What pays is dodging a car about to hit it,
// and hitting back when it may attack and has the speed for it.
public sealed partial class ClassicAi
{
    // Original ticks until the hit, and how far off the line it may pass and still count.
    private const double DodgeTicks = 25;
    private const double DodgeWidth = 1_100;
    private const double RamRange = 4_500;

    private int _dodge;
    private int _ramCooldown;

    /// <summary>
    /// Rams at speed and gets away again. A car that is slow, badly damaged or surrounded only gets hurt that way.
    /// </summary>
    private void ConsiderRamming(BackendCar car)
    {
        var speed = (double)car.CarPhysics.ForwardSpeed;
        var top = TopSpeedOf(car.Stats);

        if (_driver.AttackTicks > 0)
        {
            // The hit, or the miss.
            if (speed < top * 0.35 || AttackTargetGone() || !Ahead(car, _driver.AttackedCar, 70))
                _driver.AttackTicks = 0;
            if (_driver.AttackTicks == 0)
                _ramCooldown = 25;

            return;
        }

        if (_ramCooldown > 0)
        {
            _ramCooldown--;

            return;
        }

        if (speed < top * 0.45 || DamagePercent(car) > (fix64)75)
            return;
        BackendCar? target = null;
        var nearest = RamRange;
        var crowd = 0;

        foreach (var player in CachedPlayers())
        {
            if (ReferenceEquals(player, Player)
                || player.Car is not { Wasted: false, HasLeftRace: false } other
                || player.IsFake
                || !MayChase(player))
                continue;
            var distance = Distance(car, other);
            if (distance < 2_000)
                crowd++;

            if (distance >= nearest || distance < 500 || !Ahead(car, other.CarPhysics.Im, 40))
                continue;
            nearest = distance;
            target = other;
        }

        if (target is null || crowd > 2)
            return;
        StartAttack(car, target);
        _driver.AttackTicks = 45;
    }

    /// <summary>Steers out of the way of a car that is about to hit, as long as there is ground on that side.</summary>
    private void Dodge(BackendCar car)
    {
        if (_originalTick)
            _dodge = FindDodge(car);

        if (_dodge == 0)
            return;
        var control = car.Control;
        control.Left = _dodge < 0;
        control.Right = _dodge > 0;
        control.Handb = false;
        if (!control.Down)
            control.Up = true;
    }

    private int FindDodge(BackendCar car)
    {
        if (_driver.AttackTicks > 0 || car.CarPhysics.ForwardSpeed < (fix64)60)
            return 0;
        var nose = car.CarPhysics.NoseDirection;
        double noseX = (double)nose.X, noseZ = (double)nose.Z;
        var speed = (double)car.CarPhysics.ForwardSpeed;
        var soonest = DodgeTicks;
        var turn = 0;

        foreach (var player in CachedPlayers())
        {
            if (ReferenceEquals(player, Player)
                || player.Car is not { Wasted: false, HasLeftRace: false } other
                || player.IsFake
                || !IsHuntedBy(player))
                continue;
            var x = (double)(other.Position.X - car.Position.X);
            var z = (double)(other.Position.Z - car.Position.Z);

            if (x * x + z * z > 5_000.0 * 5_000)
                continue;
            var theirs = other.CarPhysics.NoseDirection;
            var theirSpeed = (double)other.CarPhysics.ForwardSpeed;
            var vx = (double)theirs.X * theirSpeed - noseX * speed;
            var vz = (double)theirs.Z * theirSpeed - noseZ * speed;
            var closing = vx * vx + vz * vz;

            if (closing < 1)
                continue;
            // In original ticks, the unit of a car's speed.
            var time = -(x * vx + z * vz) / closing;

            if (time <= 0 || time >= soonest)
                continue;
            var missX = x + vx * time;
            var missZ = z + vz * time;

            if (missX * missX + missZ * missZ > DodgeWidth * DodgeWidth)
                continue;
            soonest = time;
            // Away from the side it passes on; the player's right is (z, -x) of the nose.
            var side = missX * noseZ - missZ * noseX;
            if (Math.Abs(side) < 50)
                side = x * noseZ - z * noseX;
            turn = side > 0 ? -1 : 1;
        }

        if (turn == 0)
            return 0;
        var awayX = noseX * 0.8 + turn * noseZ * 0.6;
        var awayZ = noseZ * 0.8 - turn * noseX * 0.6;

        return HasGround(car, awayX, awayZ, 1_500) ? turn : 0;
    }

    private bool Ahead(BackendCar car, int slot, double degrees)
    {
        foreach (var player in CachedPlayers())
            if (player.Car is { } other && other.CarPhysics.Im == slot)
                return Math.Abs((double)Normalize((fix64)HeadingTo(car, other.Position.X, other.Position.Z) - Heading(car)))
                       <= degrees;

        return false;
    }

    private static double Distance(BackendCar car, BackendCar other)
    {
        var dx = (double)(other.Position.X - car.Position.X);
        var dz = (double)(other.Position.Z - car.Position.Z);

        return Math.Sqrt(dx * dx + dz * dz);
    }
}
