using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    private static readonly double[] EscapeTurns = [35, 70, 110, 150];

    private int _edgeTurn;
    private bool _edgeAhead;

    /// <summary>
    /// Brakes and turns before driving off into the sea. Only for the gamemodes that give bots an objective: an
    /// ordinary race follows its gates.
    /// </summary>
    private void AvoidEdge(BackendCar car)
    {
        if (_objective == BotObjective.Default || !car.CarPhysics.Mtouch)
            return;

        if (_originalTick)
            LookForEdge(car);

        if (!_edgeAhead)
            return;
        var control = car.Control;
        var forward = car.CarPhysics.ForwardSpeed;
        control.Left = _edgeTurn < 0;
        control.Right = _edgeTurn > 0;
        control.Handb = forward > (fix64)60;
        // Reversing swings the nose the other way, but gets the car off the edge.
        control.Up = forward < -(fix64)20;
        control.Down = !control.Up;
    }

    private bool MayChase(ClientSidePlayer target)
        => MayAttack(target)
           && (_objective == BotObjective.Default
               || target.Car is not { } car
               || !IsWaterAt(car.Position.X, car.Position.Z));

    private void LookForEdge(BackendCar car)
    {
        var physics = car.CarPhysics;
        var nose = physics.NoseDirection;
        var speed = (double)physics.ForwardSpeed;
        var sign = speed < -5 ? -1 : 1;
        var x = (double)nose.X * sign;
        var z = (double)nose.Z * sign;
        var reach = Math.Min(500 + speed * speed / 8, 7000);

        _edgeAhead = IsWater(car, x, z, 300) || IsWater(car, x, z, reach * 0.5) || IsWater(car, x, z, reach);

        if (!_edgeAhead)
            return;
        _edgeTurn = 0;

        foreach (var degrees in EscapeTurns)

            for (var side = -1; side <= 1; side += 2)
            {
                // Yaw grows to the left, so the player's right is a clockwise turn.
                var angle = -side * degrees * Math.PI / 180;
                var turnedX = x * Math.Cos(angle) - z * Math.Sin(angle);
                var turnedZ = x * Math.Sin(angle) + z * Math.Cos(angle);

                if (!HasGround(car, turnedX, turnedZ, reach))
                    continue;
                _edgeTurn = side * sign;

                return;
            }
    }

    private bool IsWater(BackendCar car, double x, double z, double distance)
        => IsWaterAt(car.Position.X + (fix64)(x * distance), car.Position.Z + (fix64)(z * distance));

    private bool HasGround(BackendCar car, double x, double z, double distance)
        => HasGroundAt(car.Position.X + (fix64)(x * distance), car.Position.Z + (fix64)(z * distance));
}
