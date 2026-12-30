using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Files;

/// <summary>The cars of a race replay, put where they were at any tick.</summary>
public sealed class RaceReplayPlayback
{
    /// <summary>Further than any car drives between two samples: a respawn or a reset.</summary>
    private const int TeleportDistance = 3000 * RaceReplayScale.Position;

    private const int FullTurn = 360 * RaceReplayScale.Angle;

    private readonly RaceReplay _replay;
    private readonly int[] _wallClock;

    public sealed class Racer
    {
        internal int[][] Channels = [];
        internal int FirstSample;

        /// <summary>Every car this racer drove and the tick it got it.</summary>
        internal (int Tick, BackendCar Car)[] Cars = [];

        /// <summary>This car's hits and repairs, in order.</summary>
        public required RaceReplayDamage[] Damage { get; init; }

        public required string Player { get; init; }
        public required bool IsLocal { get; init; }
        public required bool IsFake { get; init; }

        /// <summary>The car it drives at the tick last given to <see cref="SelectCar"/>.</summary>
        public required BackendCar Car { get; set; }

        /// <returns>Whether that is another car than before.</returns>
        public bool SelectCar(int tick)
        {
            var current = Cars[0].Car;

            foreach (var (from, car) in Cars)
                if (from <= tick)
                    current = car;

            if (ReferenceEquals(current, Car))
                return false;
            Car = current;

            return true;
        }

        internal int Value(RaceReplayChannel channel, int sample)
        {
            var values = Channels[(int)channel];

            return values[Math.Clamp(sample - FirstSample, 0, values.Length - 1)];
        }

        internal RaceReplayFlags FlagsAt(int sample) => (RaceReplayFlags)Value(RaceReplayChannel.Flags, sample);

        public int DamageAt(int tick) => Value(RaceReplayChannel.Damage, tick / RaceReplay.SampleTicks);

        public bool WastedAt(int tick)
            => (FlagsAt(tick / RaceReplay.SampleTicks) & RaceReplayFlags.Wasted) != 0;

        public f64Euler RotationAt(int tick)
        {
            var sample = tick / RaceReplay.SampleTicks;

            return Rotation(
                Value(RaceReplayChannel.Yaw, sample),
                Value(RaceReplayChannel.Pitch, sample),
                Value(RaceReplayChannel.Roll, sample)
            );
        }
    }

    public IReadOnlyList<Racer> Racers { get; }
    public int Ticks => _replay.Header.Ticks;
    public RaceReplayCrash[] Crashes => _replay.Body.Crashes;
    public RaceReplayPiece[] Pieces => _replay.Body.Pieces;

    public RaceReplayPlayback(RaceReplay replay)
    {
        _replay = replay;
        var (header, body) = (replay.Header, replay.Body);

        if (header.Ticks is < 1 or > RaceReplayRecorder.MaxTicks || body.Cars.Length == 0)
            throw new InvalidDataException("The race replay is empty.");
        var samples = (header.Ticks - 1) / RaceReplay.SampleTicks + 1;
        var racers = new Racer[body.Cars.Length];

        for (var i = 0; i < racers.Length; i++)
        {
            var car = body.Cars[i];

            if (car.Channels.Length != (int)RaceReplayChannel.Count
                || car.FirstSample < 0
                || car.FirstSample >= samples
                || !BackendCar.IsDrivable(car.Model)
                || !car.OtherModels.All(BackendCar.IsDrivable)
                || car.Swaps.Any(swap => swap.Model < 0 || swap.Model > car.OtherModels.Length))
                throw new InvalidDataException($"{car.Player}'s car is damaged in this race replay.");
            var index = i;
            BackendCar Build(Rad3d model, CarCosmetics? cosmetics)
                => new(model, index, 0, 0, false) { Cosmetics = CarCosmetics.Normalize(cosmetics) };

            var first = Build(car.Model, car.Cosmetics);
            racers[i] = new Racer
            {
                Cars =
                [
                    (0, first),
                    .. car.Swaps.Select(swap => (
                            swap.Tick,
                            Build(swap.Model == 0 ? car.Model : car.OtherModels[swap.Model - 1], swap.Cosmetics)
                        )
                    )
                ],
                Player = car.Player,
                IsLocal = car.IsLocal,
                IsFake = car.IsFake,
                FirstSample = car.FirstSample,
                Channels = Array.ConvertAll(
                    car.Channels,
                    column => RaceReplayColumn.Decode(column, samples - car.FirstSample)
                ),
                Damage = body.Damage.Where(hit => hit.Car == index && hit.Wheel is >= 0 and < 4).ToArray(),
                Car = first
            };
        }

        Racers = racers;
        _wallClock = body.WallMinutes is null ? [] : RaceReplayColumn.Decode(body.WallClock, samples);
    }

    /// <summary>Puts every car, and the closing walls, where they were at this tick.</summary>
    public void Apply(int tick, BackendStage? stage)
    {
        tick = Math.Clamp(tick, 0, Ticks - 1);
        var sample = tick / RaceReplay.SampleTicks;
        var part = tick % RaceReplay.SampleTicks / (double)RaceReplay.SampleTicks;

        foreach (var racer in Racers)
        {
            racer.SelectCar(tick);
            Apply(racer, sample, part);
        }

        if (stage is null || _replay.Body.WallMinutes is not { } minutes)
            return;
        if (stage.Walls.MinutesToGo is null)
            stage.Walls.Begin(minutes, stage.StageLoader);
        stage.Walls.Update(_wallClock[sample] / 60_000.0);
    }

    private static void Apply(Racer racer, int sample, double part)
    {
        var car = racer.Car;
        var physics = car.CarPhysics;
        int At(RaceReplayChannel channel) => racer.Value(channel, sample);
        int Next(RaceReplayChannel channel) => racer.Value(channel, sample + 1);

        double Distance(RaceReplayChannel channel) => (double)Next(channel) - At(channel);
        var (dx, dy, dz) = (Distance(RaceReplayChannel.X), Distance(RaceReplayChannel.Y), Distance(RaceReplayChannel.Z));
        if (dx * dx + dy * dy + dz * dz > (double)TeleportDistance * TeleportDistance)
            part = 0;

        fix64 Between(RaceReplayChannel channel, int scale)
            => (fix64)((At(channel) + Distance(channel) * part) / scale);

        car.Position = new f64Vector3(
            Between(RaceReplayChannel.X, RaceReplayScale.Position),
            Between(RaceReplayChannel.Y, RaceReplayScale.Position),
            Between(RaceReplayChannel.Z, RaceReplayScale.Position)
        );

        var (yaw, pitch, roll) = (
            Turn(RaceReplayChannel.Yaw),
            Turn(RaceReplayChannel.Pitch),
            Turn(RaceReplayChannel.Roll));
        // Past vertical the same pose is written with other angles, and halfway between the two is neither.
        if (Math.Max(Math.Abs(yaw), Math.Max(Math.Abs(pitch), Math.Abs(roll))) > FullTurn / 4)
            (yaw, pitch, roll) = (0, 0, 0);
        car.Rotation = Rotation(
            At(RaceReplayChannel.Yaw) + yaw * part,
            At(RaceReplayChannel.Pitch) + pitch * part,
            At(RaceReplayChannel.Roll) + roll * part
        );
        physics.Pzy = car.Rotation.Zy.Degrees;
        physics.Pxy = car.Rotation.Xy.Degrees;

        // The short way round, because an angle may have wrapped between the samples.
        double Turn(RaceReplayChannel channel) => Math.IEEERemainder(Distance(channel), FullTurn);
        fix64 Angle(RaceReplayChannel channel)
            => (fix64)((At(channel) + Turn(channel) * part) / RaceReplayScale.Angle);

        physics.Cxz = Angle(RaceReplayChannel.CameraYaw);
        physics.StaticCameraXz = Angle(RaceReplayChannel.StaticCameraYaw);
        physics.Mxz = Angle(RaceReplayChannel.TravelYaw);
        var spin = f64AngleSingle.FromDegrees(Angle(RaceReplayChannel.WheelSpin));
        car.WheelAngle = car.WheelAngle with { Zy = spin };
        car.TurningWheelAngle = car.TurningWheelAngle with
        {
            Zy = spin, Xz = f64AngleSingle.FromDegrees(Angle(RaceReplayChannel.WheelSteer))
        };

        var velocity = new f64Vector3(
            Between(RaceReplayChannel.VelocityX, RaceReplayScale.Velocity),
            Between(RaceReplayChannel.VelocityY, RaceReplayScale.Velocity),
            Between(RaceReplayChannel.VelocityZ, RaceReplayScale.Velocity)
        );

        for (var i = 0; i < 4; i++)
        {
            physics.Scx[i] = velocity.X;
            physics.Scy[i] = velocity.Y;
            physics.Scz[i] = velocity.Z;
        }

        physics.Speed = Between(RaceReplayChannel.Speed, RaceReplayScale.Velocity);
        physics.Power = Between(RaceReplayChannel.Power, RaceReplayScale.Velocity);
        physics.DamagePoints = At(RaceReplayChannel.Damage);
        car.CurrentLap = (byte)At(RaceReplayChannel.Lap);
        car.CurrentCheckpoint = (ushort)At(RaceReplayChannel.Checkpoint);
        car.Placement = At(RaceReplayChannel.Place);

        var flags = racer.FlagsAt(sample);
        bool Has(RaceReplayFlags flag) => (flags & flag) != 0;
        car.Control.Up = Has(RaceReplayFlags.Up);
        car.Control.Down = Has(RaceReplayFlags.Down);
        car.Control.Left = Has(RaceReplayFlags.Left);
        car.Control.Right = Has(RaceReplayFlags.Right);
        car.Control.Handb = Has(RaceReplayFlags.Handbrake);
        physics.Mtouch = Has(RaceReplayFlags.Mtouch);
        physics.Wtouch = Has(RaceReplayFlags.Wtouch);
        physics.Gtouch = Has(RaceReplayFlags.Gtouch);
        physics.BadLanding = Has(RaceReplayFlags.BadLanding);
        physics.Wasted = Has(RaceReplayFlags.Wasted);
        physics.Drowned = Has(RaceReplayFlags.Drowned);
        physics.Skid = (sbyte)(Has(RaceReplayFlags.Skidding) ? 1 : 0);
        physics.StuntState = (sbyte)(Has(RaceReplayFlags.Stunting) ? 2 : 0);
        physics.SetReplayContact(Has(RaceReplayFlags.Grounded), Has(RaceReplayFlags.Scraping));
    }

    private static f64Euler Rotation(double yaw, double pitch, double roll) => new(
        f64AngleSingle.FromDegrees((fix64)(yaw / RaceReplayScale.Angle)),
        f64AngleSingle.FromDegrees((fix64)(pitch / RaceReplayScale.Angle)),
        f64AngleSingle.FromDegrees((fix64)(roll / RaceReplayScale.Angle))
    );

    /// <summary>Bends the car's body the way this hit did.</summary>
    public static void Hit(Racer racer, in RaceReplayDamage hit)
    {
        var amount = (fix64)hit.Amount;

        switch (hit.Kind)
        {
            case RaceReplayDamageKind.X:
                racer.Car.DamageX(hit.Wheel, amount);

                break;
            case RaceReplayDamageKind.Y:
                racer.Car.DamageY(hit.Wheel, amount, hit.Grounded, hit.RoofHits, hit.Squash);

                break;
            case RaceReplayDamageKind.Z:
                racer.Car.DamageZ(hit.Wheel, amount);

                break;
            case RaceReplayDamageKind.Repair:
                racer.Car.Fix();

                break;
        }
    }

    public void Crash(in RaceReplayCrash crash)
    {
        if ((uint)crash.Car >= (uint)Racers.Count)
            return;
        Racers[crash.Car].Car.CarPhysics.ReplayCrashSound(
            new CrashSoundEvent(
                new CrashSoundContact(crash.FirstCar, crash.FirstPoint, crash.SecondCar, crash.SecondPoint, crash.Surface),
                new Vector3(crash.X, crash.Y, crash.Z),
                crash.Strength,
                crash.Kind
            )
        );
    }
}
