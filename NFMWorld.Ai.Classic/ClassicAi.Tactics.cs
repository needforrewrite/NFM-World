using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld.Ai.Classic;

public sealed partial class ClassicAi
{
    /// <summary>The original's 2000 in 1/100-unit squared distance, in <see cref="DistanceSquared10"/> units.</summary>
    // ---- personality -----------------------------------------------------------------

    private fix64 Rank(BackendCar car)
    {
        var others = RacersWithCars();

        return others > 1 ? ((fix64)car.Placement * (fix64)6) / (fix64)(others - 1) : fix64.Zero;
    }

    /// <summary>
    /// Ranks the drivers by checkpoints passed, then by distance to the next one.
    /// </summary>
    /// <remarks>
    /// The same comparison as <see cref="CheckPointHelper.CalculatePositions"/>, kept here
    /// rather than called: a bot sharing the original would also be steering the HUD's
    /// standings, which it has no business doing. Every bot writing the same permutation is
    /// harmless; every bot overwriting the race's order with its own view would not be.
    /// </remarks>
    private void RankCars()
    {
        var stage = CurrentStage;
        var nsp = stage.Checkpoints.Count;

        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].Car is { } carA)
                carA.Placement = 0;
        }

        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].Car is not { } carA)
                continue;

            for (var j = i + 1; j < Players.Count; j++)
            {
                if (Players[j].Car is not { } carB)
                    continue;

                // Dead cars rank behind every live one, so their progress cannot push a live car
                // down the order the HUD reads.

                if (carA.Wasted != carB.Wasted)
                {
                    if (carA.Wasted)
                        carA.Placement++;
                    else
                        carB.Placement++;

                    continue;
                }

                if (carA.TotalCheckpoint != carB.TotalCheckpoint)
                {
                    if (carA.TotalCheckpoint < carB.TotalCheckpoint)
                        carA.Placement++;
                    else
                        carB.Placement++;

                    continue;
                }

                if (nsp == 0)
                {
                    carB.Placement++;

                    continue;
                }

                var next = carA.CurrentCheckpoint;
                if (next >= nsp)
                    next = 0;
                var checkpoint = stage.Checkpoints[next];
                if (DistanceSquared10(carA.Position.X, carA.Position.Z, checkpoint.Position.X, checkpoint.Position.Z)
                    > DistanceSquared10(carB.Position.X, carB.Position.Z, checkpoint.Position.X, checkpoint.Position.Z))
                    carA.Placement++;
                else
                    carB.Placement++;
            }
        }
    }

    // ---- attacking -------------------------------------------------------------------

    private void ChooseWhomToAttack(BackendCar car)
    {
        if (_driver.AttackTicks != 0)
            return;

        if (EffectiveWasting)
        {
            BackendCar? nearest = null;
            var nearestDistance = fix64.MaxValue;

            for (var i = 0; i < Players.Count; i++)
            {
                if (Players[i].Car is not { } other || ReferenceEquals(other, car))
                    continue;
                if (Players[i].IsFake || other.Wasted || other.HasLeftRace)
                    continue;

                // Mixed races: hunt the leader, who is the car racing for the win.
                var distance = WastingMode
                    ? DistanceSquared10(car.Position.X, car.Position.Z, other.Position.X, other.Position.Z)
                    : (fix64)other.Placement * (fix64)1_000_000_000;

                if (distance < nearestDistance)
                {
                    nearest = other;
                    nearestDistance = distance;
                }
            }

            if (nearest is not null)
                StartAttack(car, nearest);

            return;
        }

        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].Car is not { } other || ReferenceEquals(other, car))
                continue;
            if (Players[i].IsFake || other.Wasted)
                continue;

            ConsiderAttacking(car, other);
        }
    }

    private void ConsiderAttacking(BackendCar car, BackendCar other)
    {
        if (_driver.AttackTicks != 0)
            return;

        // Only the player is fair game in a normal race: the original zeroes the chance for
        // any other car. Wasting mode picks its target globally in ChooseWhomToAttack.
        if (!ReferenceEquals(other, RivalCar(car)))
            return;

        // Chasing a car takes the bot off the path. Never do it on the approach to a gate:
        // that is how a driver loses a checkpoint it was about to clear.

        if (_driver.Missed || _lastDecision.NearGate)
            return;

        var mad = car.CarPhysics;

        // A damaged car races for the line, it does not pick a fight.
        if ((fix64)100 * mad.DamagePoints / (fix64)mad.Stat.Maxmag > (fix64)50)
            return;

        var heading = Heading(car);
        var headingToOther = Normalize((fix64)HeadingTo(car, other.Position.X, other.Position.Z));
        var angleOff = FixedMath.Abs(Normalize(heading - headingToOther));

        var attackRange = (fix64)2000 * (FixedMath.Abs(other.TotalCheckpoint - car.TotalCheckpoint) + 1);
        var sight = (fix64)85 + ((fix64)15 * (FixedMath.Abs(other.TotalCheckpoint - car.TotalCheckpoint) + 1));

        if (angleOff >= sight
            || DistanceSquared10(car.Position.X, car.Position.Z, other.Position.X, other.Position.Z) >= attackRange
            || !_driver.Afta
            || car.CarPhysics.Power <= PowerNeededToAttack)
            return;

        var closeness = (fix64)35 - (FixedMath.Abs(other.TotalCheckpoint - car.TotalCheckpoint) * (fix64)10);
        if (closeness < fix64.One)
            closeness = fix64.One;

        var chance = ((Rank(car) + 1) * ((fix64)7 - Rank(other))) / closeness;

        // A bot only bothers while it is behind: ahead of the player it just races.
        if (Rank(RivalCar(car)) < Rank(car))
            chance = fix64.Zero;
        if (chance > (fix64)0.7f)
            chance = (fix64)0.7f;

        if (Sim() < chance)
            StartAttack(car, other);
    }

    // The original raises the bar on some stages and for some car types; without either,
    // the baseline is the whole rule.
    private static readonly fix64 PowerNeededToAttack = (fix64)60;

    private bool AttackTargetGone()
    {
        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].Car is { } pc && pc.CarPhysics.Im == _driver.AttackedCar && !ReferenceEquals(Players[i], Player))
                return pc.Wasted || pc.HasLeftRace;
        }

        return true;
    }

    private void StartAttack(BackendCar car, BackendCar other)
    {
        _driver.AttackTicks = EffectiveWasting
            ? 240
            : 40 * (Math.Abs(other.TotalCheckpoint - car.TotalCheckpoint) + 1);
        if (_driver.AttackTicks > 500)
            _driver.AttackTicks = 500;

        _driver.LeadAhead = Sim();
        _driver.AttackedCar = other.CarPhysics.Im;
        _driver.SharpTurn = (int)FixedMath.Floor(fix64.One + (Sim() * (fix64)2));
        if (_driver.SharpTurn == SharpTurn.LiftGas)
            _driver.SharpTurn = SharpTurn.Handbrake;
    }
}
