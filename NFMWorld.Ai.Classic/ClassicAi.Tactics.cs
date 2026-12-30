using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;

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

    private struct RankEntry
    {
        public BackendCar? Car;
        public bool Wasted;
        public int Total;
        public fix64 X, Z, Cx, Cz;
        public int Placement;
    }

    private RankEntry[] _rank = [];
    private ObservableUnlimitedArray<ClientSidePlayer>? _playersSource;
    private ClientSidePlayer[] _playersCache = [];
    private BackendStage? _checkpointStage;
    private StageObject[] _checkpointCache = [];
    private BackendStage? _fixHoopStage;
    private StageObject[] _fixHoopCache = [];

    private ClientSidePlayer[] CachedPlayers()
    {
        var players = gamemode.Players;
        var count = players.Count;

        if (!ReferenceEquals(_playersSource, players) || _playersCache.Length != count)
        {
            _playersSource = players;
            _playersCache = new ClientSidePlayer[count];
            for (var i = 0; i < count; i++)
                _playersCache[i] = players[i];
        }

        return _playersCache;
    }

    private StageObject[] CachedCheckpoints(BackendStage stage)
    {
        var checkpoints = stage.Checkpoints;
        var count = checkpoints.Count;

        if (!ReferenceEquals(_checkpointStage, stage) || _checkpointCache.Length != count)
        {
            _checkpointStage = stage;
            _checkpointCache = new StageObject[count];
            for (var i = 0; i < count; i++)
                _checkpointCache[i] = checkpoints[i];
        }

        return _checkpointCache;
    }

    private StageObject[] CachedFixHoops(BackendStage stage)
    {
        var hoops = stage.FixHoops;
        var count = hoops.Count;

        if (!ReferenceEquals(_fixHoopStage, stage) || _fixHoopCache.Length != count)
        {
            _fixHoopStage = stage;
            _fixHoopCache = new StageObject[count];
            for (var i = 0; i < count; i++)
                _fixHoopCache[i] = hoops[i];
        }

        return _fixHoopCache;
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
    private void RankCars(ClientSidePlayer[] players, BackendStage stage)
    {
        var count = players.Length;
        var checkpoints = CachedCheckpoints(stage);
        var nsp = checkpoints.Length;

        if (_rank.Length < count)
            _rank = new RankEntry[Math.Max(count, _rank.Length * 2)];

        for (var i = 0; i < count; i++)
        {
            ref var entry = ref _rank[i];
            entry = default;

            if (players[i].Car is not { } car)
                continue;

            entry.Car = car;
            entry.Wasted = car.Wasted;
            entry.Total = car.TotalCheckpoint;

            if (nsp == 0)
                continue;

            var next = car.CurrentCheckpoint;
            if (next >= nsp)
                next = 0;
            var checkpoint = checkpoints[next];
            entry.Cx = checkpoint.Position.X;
            entry.Cz = checkpoint.Position.Z;
            var pos = car.Position;
            entry.X = pos.X;
            entry.Z = pos.Z;
        }

        for (var i = 0; i < count; i++)
        {
            ref var carA = ref _rank[i];

            if (carA.Car is null)
                continue;

            for (var j = i + 1; j < count; j++)
            {
                ref var carB = ref _rank[j];

                if (carB.Car is null)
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

                if (carA.Total != carB.Total)
                {
                    if (carA.Total < carB.Total)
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

                if (DistanceSquared10(carA.X, carA.Z, carA.Cx, carA.Cz)
                    > DistanceSquared10(carB.X, carB.Z, carA.Cx, carA.Cz))
                    carA.Placement++;
                else
                    carB.Placement++;
            }
        }

        for (var i = 0; i < count; i++)
            if (_rank[i].Car is { } car)
                car.Placement = _rank[i].Placement;
    }

    // ---- attacking -------------------------------------------------------------------

    private void ChooseWhomToAttack(BackendCar car)
    {
        if (EffectiveWasting)
        {
            BackendCar? best = null;
            var bestScore = double.MaxValue;
            BackendCar? current = null;
            var currentScore = double.MaxValue;
            var nose = car.CarPhysics.NoseDirection;
            var nl = Math.Sqrt((double)(nose.X * nose.X + nose.Z * nose.Z));

            for (var i = 0; i < Players.Count; i++)
            {
                if (Players[i].Car is not { } other || ReferenceEquals(other, car))
                    continue;
                if (Players[i].IsFake || other.Wasted || other.HasLeftRace || !MayChase(Players[i]))
                    continue;

                var dx = (double)(other.Position.X - car.Position.X);
                var dz = (double)(other.Position.Z - car.Position.Z);
                var dist = Math.Sqrt(dx * dx + dz * dz);
                var ahead = 0.0;
                if (nl > 1e-6 && dist > 1e-6)
                    ahead = ((double)nose.X * dx + (double)nose.Z * dz) / (nl * dist);
                // Close cars beside us are rammable; only a far car behind gets deprioritized.
                var bias = ahead >= 0.35 ? 0.85 : ahead >= -0.2 ? 1.0 : 1.6;
                var score = dist * bias;

                if (score < bestScore)
                {
                    best = other;
                    bestScore = score;
                }

                if (_driver.AttackTicks > 0 && other.CarPhysics.Im == _driver.AttackedCar)
                {
                    current = other;
                    currentScore = score;
                }
            }

            // Keep the chosen target unless another car became clearly easier to ram.
            if (best is not null && (current is null || bestScore < currentScore * 0.65))
                StartAttack(car, best);

            return;
        }

        if (_driver.AttackTicks != 0)
            return;

        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].Car is not { } other || ReferenceEquals(other, car))
                continue;
            if (Players[i].IsFake || other.Wasted || !MayChase(Players[i]))
                continue;

            ConsiderAttacking(car, other);
        }
    }

    private void ConsiderAttacking(BackendCar car, BackendCar other)
    {
        if (_driver.AttackTicks != 0 || !Settings.Attack)
            return;

        // Only the player is fair game in a normal race: the original zeroes the chance for
        // any other car. Wasting mode picks its target globally in ChooseWhomToAttack.
        if (!ReferenceEquals(other, RivalCar(car)))
            return;

        // Chasing a car takes the bot off the path. Never do it on the approach to a gate:
        // that is how a driver loses a checkpoint it was about to clear.

        var hunting = Hunting(car);

        if (!hunting && (_driver.Missed || _lastDecision.NearGate))
            return;

        var mad = car.CarPhysics;

        // A damaged car races for the line, it does not pick a fight.
        if ((fix64)100 * mad.DamagePoints / (fix64)mad.Stat.Maxmag > (fix64)50)
            return;

        var heading = Heading(car);
        var headingToOther = Normalize((fix64)HeadingTo(car, other.Position.X, other.Position.Z));
        var angleOff = FixedMath.Abs(Normalize(heading - headingToOther));

        var attackRange = FixedMath.Max(
            Settings.AttackMinRange,
            Settings.AttackRange * (FixedMath.Abs(other.TotalCheckpoint - car.TotalCheckpoint) + 1)
        );
        var sight = Settings.AttackSight + ((fix64)15 * (FixedMath.Abs(other.TotalCheckpoint - car.TotalCheckpoint) + 1));

        if (angleOff >= sight
            || DistanceSquared10(car.Position.X, car.Position.Z, other.Position.X, other.Position.Z) >= attackRange
            || !_driver.Afta && !hunting
            || car.CarPhysics.Power <= Settings.AttackPower && !hunting)
            return;

        // A hunter has come the wrong way round for exactly this.
        if (hunting)
        {
            StartAttack(car, other);

            return;
        }

        var closeness = (fix64)35 - (FixedMath.Abs(other.TotalCheckpoint - car.TotalCheckpoint) * (fix64)10);
        if (closeness < fix64.One)
            closeness = fix64.One;

        var chance = ((Rank(car) + 1) * ((fix64)7 - Rank(other))) / closeness * Settings.AttackScale;

        // A bot only bothers while it is behind: ahead of the player it just races.
        if (Rank(RivalCar(car)) < Rank(car))
            chance = fix64.Zero;
        if (chance > Settings.AttackMaxChance)
            chance = Settings.AttackMaxChance;

        if (Sim() < chance)
            StartAttack(car, other);
    }

    private bool AttackTargetGone()
    {
        for (var i = 0; i < Players.Count; i++)
        {
            if (Players[i].Car is { } pc && pc.CarPhysics.Im == _driver.AttackedCar && !ReferenceEquals(Players[i], Player))
                return pc.Wasted || pc.HasLeftRace || !MayChase(Players[i]);
        }

        return true;
    }

    private void StartAttack(BackendCar car, BackendCar other)
    {
        _driver.AttackTicks = EffectiveWasting
            ? 240
            : 40 * (Math.Abs(other.TotalCheckpoint - car.TotalCheckpoint) + 1);
        if (_driver.AttackTicks > Settings.AttackMaxTicks)
            _driver.AttackTicks = Settings.AttackMaxTicks;

        _driver.LeadAhead = Sim();
        _driver.AttackedCar = other.CarPhysics.Im;
        _driver.SharpTurn = (int)FixedMath.Floor(fix64.One + (Sim() * (fix64)2));
        if (_driver.SharpTurn == SharpTurn.LiftGas)
            _driver.SharpTurn = SharpTurn.Handbrake;
    }
}
