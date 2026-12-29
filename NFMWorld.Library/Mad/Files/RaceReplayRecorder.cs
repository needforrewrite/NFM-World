using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Files;

/// <summary>
/// Records a race as this client sees it. Call <see cref="Record"/> for every car and then
/// <see cref="EndTick"/> once a physics tick.
/// </summary>
public sealed class RaceReplayRecorder
{
    /// <summary>An hour. A race left running does not fill the disk.</summary>
    public const int MaxTicks = (int)(60 * 60 * Physics.TargetTps);

    private const int MinTicks = (int)(5 * Physics.TargetTps);

    /// <summary>Hits at or below this, after the car's damage multiplier, do not bend the body.</summary>
    public const float VisibleDamage = 100;

    private readonly BackendStage _stage;
    private readonly string _stageId;
    private readonly string _gamemode;
    private readonly long _startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly Dictionary<ClientSidePlayer, Track> _tracks = [];
    private readonly List<Track> _order = [];
    private readonly List<RaceReplayDamage> _damage = [];
    private readonly List<RaceReplayCrash> _crashes = [];
    private readonly List<RaceReplayPiece> _pieces = [];
    private readonly RaceReplayColumn _wallClock = new();
    private int _tick;
    private bool _finished;

    public RaceReplayRecorder(BackendStage stage, string stageId, string gamemode)
    {
        _stage = stage;
        _stageId = stageId;
        _gamemode = gamemode;
        // Somebody who joined to watch finds pieces already broken.
        foreach (var state in stage.CaptureDestruction())
            _pieces.Add(new RaceReplayPiece { State = state });
        stage.ObjectDamaged += OnObjectDamaged;
        stage.ObjectBroken += OnObjectBroken;
    }

    public bool IsFull => _tick >= MaxTicks;

    private bool Sampling => _tick % RaceReplay.SampleTicks == 0;

    /// <param name="position">Where the car is drawn, which prediction can move away from the car itself.</param>
    public void Record(ClientSidePlayer player, f64Vector3 position, f64Euler rotation)
    {
        if (_finished || player.Car is not { } car)
            return;

        if (!_tracks.TryGetValue(player, out var track))
        {
            _tracks[player] = track = new Track(this, _order.Count, player, car, _tick / RaceReplay.SampleTicks);
            _order.Add(track);
            // Samples are only taken on some ticks; a car that appears between two starts with the next.
            if (!Sampling)
                track.FirstSample++;
        }
        else
            track.Follow(car);

        if (Sampling)
            track.Sample(car, position, rotation);
    }

    public void EndTick()
    {
        if (_finished)
            return;

        if (Sampling)
        {
            foreach (var track in _order)
                track.EndSample();
            _wallClock.Add((int)(_stage.Walls.ElapsedMinutes * 60_000));
        }

        _tick++;
    }

    /// <summary>Stops listening to the race. Null when it was too short to be worth keeping.</summary>
    public RaceReplay? Finish()
    {
        if (_finished)
            return null;
        _finished = true;
        _stage.ObjectDamaged -= OnObjectDamaged;
        _stage.ObjectBroken -= OnObjectBroken;
        foreach (var track in _order)
            track.Follow(null);
        // One that appeared after the last sample has nothing to show. Hits name cars by their index here.
        var cars = _order.TakeWhile(track => track.HasSamples).ToArray();

        if (_tick < MinTicks || cars.Length == 0)
            return null;

        return new RaceReplay(
            new RaceReplayHeader
            {
                Version = RaceReplay.CurrentVersion,
                Stage = _stageId,
                StageTitle = string.IsNullOrWhiteSpace(_stage.Name) ? _stageId : _stage.Name,
                Gamemode = _gamemode,
                RecordedAtUnixMs = _startedAt,
                // Ends on a sample.
                Ticks = (_tick - 1) / RaceReplay.SampleTicks * RaceReplay.SampleTicks + 1,
                Racers = cars.Where(track => !track.IsFake).Select(track => track.Player).ToArray()
            },
            new RaceReplayBody
            {
                Stage = RadpackReader.IsArchiveId(_stageId) ? null : _stage.StageLoader,
                Cars = cars.Select(track => track.ToCar()).ToArray(),
                Damage = _damage.ToArray(),
                Crashes = _crashes.ToArray(),
                Pieces = _pieces.ToArray(),
                WallMinutes = _stage.Walls.MinutesToGo,
                WallClock = _stage.Walls.MinutesToGo is null ? [] : _wallClock.ToArray()
            }
        );
    }

    private void OnObjectDamaged(StageObject piece, bool shatter) => AddPiece(piece, default);

    private void OnObjectBroken(StageObject piece, f64Vector3 velocity, bool shatter) => AddPiece(piece, velocity);

    private void AddPiece(StageObject piece, f64Vector3 velocity)
        => _pieces.Add(
            new RaceReplayPiece
            {
                Tick = _tick,
                State = new StagePieceState
                {
                    PieceId = piece.DestructionId, Damage = piece.Damage, Velocity = velocity, Deformation = piece.Deformation
                }
            }
        );

    private sealed class Track
    {
        private readonly RaceReplayRecorder _owner;
        private readonly int _index;
        private readonly bool _isLocal;
        private readonly List<Rad3d> _models;
        private readonly List<RaceReplaySwap> _swaps = [];
        private readonly CarCosmetics _cosmetics;
        private readonly RaceReplayColumn[] _columns = new RaceReplayColumn[(int)RaceReplayChannel.Count];
        private BackendCar? _car;
        private bool _sampled;

        public string Player { get; }
        public bool IsFake { get; }
        public int FirstSample { get; set; }
        public bool HasSamples { get; private set; }

        public Track(RaceReplayRecorder owner, int index, ClientSidePlayer player, BackendCar car, int firstSample)
        {
            _owner = owner;
            _index = index;
            _isLocal = player.Info.IsClientPlayer;
            _models = [car.Rad];
            _cosmetics = car.Cosmetics;
            Player = player.Info.PlayerName;
            IsFake = player.IsFake;
            FirstSample = firstSample;
            for (var i = 0; i < _columns.Length; i++)
                _columns[i] = new RaceReplayColumn();
            Follow(car);
        }

        /// <summary>Listens to this car instead of the last one. A gamemode may swap it, and the new one is undamaged.</summary>
        public void Follow(BackendCar? car)
        {
            if (ReferenceEquals(car, _car))
                return;

            if (_car is { } old)
            {
                old.DamagedX -= OnDamagedX;
                old.DamagedY -= OnDamagedY;
                old.DamagedZ -= OnDamagedZ;
                old.Fixed -= OnFixed;
                old.CarPhysics.SfxPlayCrash -= OnCrash;

                if (car is not null)
                {
                    AddSwap(car);
                    OnFixed();
                }
            }

            _car = car;

            if (car is null)
                return;
            car.DamagedX += OnDamagedX;
            car.DamagedY += OnDamagedY;
            car.DamagedZ += OnDamagedZ;
            car.Fixed += OnFixed;
            car.CarPhysics.SfxPlayCrash += OnCrash;
        }

        private void AddSwap(BackendCar car)
        {
            // Every swap paints a new copy of the model, and the same few come back all the time.
            var model = _models.FindIndex(known => LooksLike(known, car.Rad));

            if (model < 0)
            {
                model = _models.Count;
                _models.Add(car.Rad);
            }

            _swaps.Add(new RaceReplaySwap { Tick = _owner._tick, Model = model, Cosmetics = car.Cosmetics });
        }

        private static bool LooksLike(Rad3d a, Rad3d b)
            => a.FileName == b.FileName
               && a.Polys.Length == b.Polys.Length
               && a.Polys.Select(static poly => poly.Color).SequenceEqual(b.Polys.Select(static poly => poly.Color));

        public void Sample(BackendCar car, f64Vector3 position, f64Euler rotation)
        {
            _sampled = HasSamples = true;
            var physics = car.CarPhysics;
            var velocity = physics.SummedWheelVelocity;

            Add(RaceReplayChannel.X, position.X, RaceReplayScale.Position);
            Add(RaceReplayChannel.Y, position.Y, RaceReplayScale.Position);
            Add(RaceReplayChannel.Z, position.Z, RaceReplayScale.Position);
            Add(RaceReplayChannel.Yaw, rotation.Xz.Degrees, RaceReplayScale.Angle);
            Add(RaceReplayChannel.Pitch, rotation.Zy.Degrees, RaceReplayScale.Angle);
            Add(RaceReplayChannel.Roll, rotation.Xy.Degrees, RaceReplayScale.Angle);
            Add(RaceReplayChannel.CameraYaw, physics.Cxz, RaceReplayScale.Angle);
            Add(RaceReplayChannel.StaticCameraYaw, physics.StaticCameraXz, RaceReplayScale.Angle);
            Add(RaceReplayChannel.TravelYaw, physics.Mxz, RaceReplayScale.Angle);
            Add(RaceReplayChannel.VelocityX, velocity.X / 4, RaceReplayScale.Velocity);
            Add(RaceReplayChannel.VelocityY, velocity.Y / 4, RaceReplayScale.Velocity);
            Add(RaceReplayChannel.VelocityZ, velocity.Z / 4, RaceReplayScale.Velocity);
            Add(RaceReplayChannel.Speed, physics.Speed, RaceReplayScale.Velocity);
            Add(RaceReplayChannel.Power, physics.Power, RaceReplayScale.Velocity);
            Add(RaceReplayChannel.WheelSpin, car.TurningWheelAngle.Zy.Degrees, RaceReplayScale.Angle);
            Add(RaceReplayChannel.WheelSteer, car.TurningWheelAngle.Xz.Degrees, RaceReplayScale.Angle);
            // Played back on the car's own stats, without what the gamemode added to them.
            _columns[(int)RaceReplayChannel.Damage].Add(
                car.Stats.Maxmag == car.Rad.Stats.Maxmag || car.Stats.Maxmag <= 0
                    ? physics.DamagePoints
                    : (int)Math.Min((double)physics.DamagePoints / car.Stats.Maxmag * car.Rad.Stats.Maxmag, int.MaxValue)
            );
            _columns[(int)RaceReplayChannel.Flags].Add((int)Flags(car));
            _columns[(int)RaceReplayChannel.Lap].Add(car.CurrentLap);
            _columns[(int)RaceReplayChannel.Checkpoint].Add(car.CurrentCheckpoint);
            _columns[(int)RaceReplayChannel.Place].Add(car.Placement);
        }

        /// <summary>A car that was not there this time stays where it was, so the columns keep their length.</summary>
        public void EndSample()
        {
            if (!_sampled && HasSamples)
                foreach (var column in _columns)
                    column.Repeat();
            else if (!HasSamples)
                FirstSample++;
            _sampled = false;
        }

        public RaceReplayCar ToCar() => new()
        {
            Player = Player,
            Model = _models[0],
            OtherModels = [.. _models.Skip(1)],
            Swaps = [.. _swaps],
            Cosmetics = _cosmetics,
            IsLocal = _isLocal,
            IsFake = IsFake,
            FirstSample = FirstSample,
            Channels = Array.ConvertAll(_columns, static column => column.ToArray())
        };

        private void Add(RaceReplayChannel channel, fix64 value, int scale)
            => _columns[(int)channel].Add(
                (int)Math.Clamp(Math.Round((double)value * scale), int.MinValue, int.MaxValue)
            );

        private static RaceReplayFlags Flags(BackendCar car)
        {
            var physics = car.CarPhysics;
            var control = car.Control;

            return Flag(control.Up, RaceReplayFlags.Up)
                   | Flag(control.Down, RaceReplayFlags.Down)
                   | Flag(control.Left, RaceReplayFlags.Left)
                   | Flag(control.Right, RaceReplayFlags.Right)
                   | Flag(control.Handb, RaceReplayFlags.Handbrake)
                   | Flag(physics.Mtouch, RaceReplayFlags.Mtouch)
                   | Flag(physics.Wtouch, RaceReplayFlags.Wtouch)
                   | Flag(physics.Gtouch, RaceReplayFlags.Gtouch)
                   | Flag(physics.BadLanding, RaceReplayFlags.BadLanding)
                   | Flag(physics.Wasted, RaceReplayFlags.Wasted)
                   | Flag(physics.Drowned, RaceReplayFlags.Drowned)
                   | Flag(physics.Grounded, RaceReplayFlags.Grounded)
                   | Flag(physics.IsGroundScraping, RaceReplayFlags.Scraping)
                   | Flag(physics.Skid == 1, RaceReplayFlags.Skidding)
                   | Flag(physics.StuntState != 0, RaceReplayFlags.Stunting);

            static RaceReplayFlags Flag(bool set, RaceReplayFlags flag) => set ? flag : RaceReplayFlags.None;
        }

        private void OnDamagedX(CarStats stats, int wheel, fix64 amount)
            => AddDamage(stats, RaceReplayDamageKind.X, wheel, amount);

        private void OnDamagedY(CarStats stats, int wheel, fix64 amount, bool grounded, int roofHits, int squash)
            => AddDamage(stats, RaceReplayDamageKind.Y, wheel, amount, grounded, roofHits, squash);

        private void OnDamagedZ(CarStats stats, int wheel, fix64 amount)
            => AddDamage(stats, RaceReplayDamageKind.Z, wheel, amount);

        private void AddDamage(
            CarStats stats,
            RaceReplayDamageKind kind,
            int wheel,
            fix64 amount,
            bool grounded = false,
            int roofHits = 0,
            int squash = 0
        )
        {
            if (Math.Abs((float)amount * (float)stats.Dammult) > VisibleDamage)
                _owner._damage.Add(
                    new RaceReplayDamage
                    {
                        Tick = _owner._tick, Car = _index, Kind = kind, Wheel = wheel, Amount = (float)amount,
                        Grounded = grounded, RoofHits = roofHits, Squash = squash
                    }
                );
        }

        private void OnFixed()
            => _owner._damage.Add(
                new RaceReplayDamage { Tick = _owner._tick, Car = _index, Kind = RaceReplayDamageKind.Repair }
            );

        private void OnCrash(object? sender, CrashSoundEvent crash)
        {
            if (!crash.IsAudible)
                return;
            _owner._crashes.Add(
                new RaceReplayCrash
                {
                    Tick = _owner._tick, Car = _index,
                    FirstCar = crash.Contact.FirstCar, FirstPoint = crash.Contact.FirstPoint,
                    SecondCar = crash.Contact.SecondCar, SecondPoint = crash.Contact.SecondPoint,
                    Surface = crash.Contact.Surface,
                    X = crash.Position.X, Y = crash.Position.Y, Z = crash.Position.Z,
                    Strength = crash.Strength, Kind = crash.Kind
                }
            );
        }
    }
}
