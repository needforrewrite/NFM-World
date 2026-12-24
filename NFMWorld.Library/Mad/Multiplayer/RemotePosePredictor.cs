using Maxine.Extensions.Collections;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary;

/// A visual pose in CarFrame field order and units: position X/Y/Z, then rotation
/// Xz, Pxy, Pzy in degrees (stored verbatim, interpolated shortest-arc per axis).
/// This is render-only state; physics/gameplay state stays with the caller.
public readonly struct RemotePose
{
    public readonly fix64 X;
    public readonly fix64 Y;
    public readonly fix64 Z;
    public readonly fix64 Xz;
    public readonly fix64 Pxy;
    public readonly fix64 Pzy;

    public RemotePose(fix64 x, fix64 y, fix64 z, fix64 xz, fix64 pxy, fix64 pzy)
    {
        X = x;
        Y = y;
        Z = z;
        Xz = xz;
        Pxy = pxy;
        Pzy = pzy;
    }

    public static RemotePose FromCarFrame(in CarFrame frame)
        => new(
            frame.CarPosition.X,
            frame.CarPosition.Y,
            frame.CarPosition.Z,
            frame.CarRotation.Xz,
            frame.CarRotation.Pxy,
            frame.CarRotation.Pzy
        );

    public void ApplyTo(ref CarFrame frame)
    {
        frame.CarPosition.X = X;
        frame.CarPosition.Y = Y;
        frame.CarPosition.Z = Z;
        frame.CarRotation.Xz = Xz;
        frame.CarRotation.Pxy = Pxy;
        frame.CarRotation.Pzy = Pzy;
    }

    public static RemotePose operator +(RemotePose a, RemotePose b)
        => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.Xz + b.Xz, a.Pxy + b.Pxy, a.Pzy + b.Pzy);

    public static RemotePose operator -(RemotePose a, RemotePose b)
        => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.Xz - b.Xz, a.Pxy - b.Pxy, a.Pzy - b.Pzy);

    public static fix64 WrapAngleDegrees(fix64 degrees)
    {
        var wrapped = (degrees + 180) % 360;
        if (fix64.Abs(wrapped) != wrapped)
            wrapped += 360;

        return wrapped - 180;
    }

    internal static fix64 AngleDelta(fix64 from, fix64 to) => WrapAngleDegrees(to - from);

    internal RemotePose WithWrappedAngles()
        => new(X, Y, Z, WrapAngleDegrees(Xz), WrapAngleDegrees(Pxy), WrapAngleDegrees(Pzy));
}

public readonly struct RemotePoseSnapshot
{
    public readonly RemotePose Pose;
    public readonly TimeSpan RemoteTimestamp;
    public readonly TimeSpan LocalReceivedAt;
    public readonly TimeSpan CaptureAge;
    internal (fix64 X, fix64 Z)? HorizontalVelocity { get; private init; }
    internal (SafeInlineArray4<fix64> X, SafeInlineArray4<fix64> Z) Wheels { get; private init; }

    public RemotePoseSnapshot(
        RemotePose pose,
        TimeSpan remoteTimestamp,
        TimeSpan localReceivedAt,
        TimeSpan captureAge = default
    )
    {
        Pose = pose;
        RemoteTimestamp = remoteTimestamp;
        LocalReceivedAt = localReceivedAt;
        CaptureAge = captureAge < TimeSpan.Zero ? TimeSpan.Zero : captureAge;
    }

    // Catch-up ticks can share a send timestamp, but each advances one physics step.
    public static TimeSpan SimulationInterval(uint tick, uint previous)
        => TimeSpan.FromSeconds(TickSequence.SignedDelta(tick, previous) / (double)Physics.TargetTps);

    public static RemotePoseSnapshot FromCarFrame(
        in CarFrame frame,
        TimeSpan remoteTimestamp,
        TimeSpan localReceivedAt,
        TimeSpan captureAge = default
    )
    {
        // Drive advances X/Z from the mean wheel velocity. Position differences still
        // describe the previous step when the car has just braked or hit something.
        var x = fix64.Zero;
        var z = fix64.Zero;

        for (var i = 0; i < 4; i++)
        {
            x += frame.WheelVelocities.Scx[i];
            z += frame.WheelVelocities.Scz[i];
        }

        var scale = fix64.Quarter * (fix64)Physics.OriginalTps;

        return new RemotePoseSnapshot(RemotePose.FromCarFrame(frame), remoteTimestamp, localReceivedAt, captureAge)
        {
            HorizontalVelocity = (x * scale, z * scale),
            Wheels = (frame.WheelVelocities.Scx, frame.WheelVelocities.Scz)
        };
    }
}

public enum RemotePosePushResult
{
    Accepted,
    DuplicateOrOutOfOrder,
    Snapped,
}

public enum RemotePoseSampleKind
{
    Interpolated,
    Extrapolated,
    ExtrapolationCapped,
    Held,
    Snapped,
}

public struct RemotePosePredictorOptions
{
    public TimeSpan InterpolationDelay;
    public TimeSpan MaxExtrapolation;
    public int MaxSnapshots;
    public TimeSpan MaxSnapshotGap;
    public TimeSpan MaxClockOffsetCorrectionPerPush;
    public fix64 SnapSlackDistance;
    public fix64 SnapAngleSlackDegrees;
    public fix64 MaxSpeed;
    public fix64 MaxAngularSpeedDegreesPerSecond;
    public fix64 CorrectionDecaySpeed;
    public fix64 CorrectionAngleDecayDegreesPerSecond;

    public static RemotePosePredictorOptions Default => new()
    {
        InterpolationDelay = TimeSpan.Zero,
        MaxExtrapolation = TimeSpan.FromMilliseconds(100),
        MaxSnapshots = 32,
        MaxSnapshotGap = TimeSpan.FromSeconds(1),
        MaxClockOffsetCorrectionPerPush = TimeSpan.FromMilliseconds(5),
        SnapSlackDistance = (fix64)50,
        SnapAngleSlackDegrees = (fix64)15,
        MaxSpeed = (fix64)10000,
        MaxAngularSpeedDegreesPerSecond = (fix64)1080,
        CorrectionDecaySpeed = (fix64)5000,
        CorrectionAngleDecayDegreesPerSecond = (fix64)720,
    };
}

/// Bounded remote pose prediction and correction smoothing for one remote car.
/// Feed timestamped snapshots with Push as packets arrive, then call TrySample
/// once per visual tick with a monotonic local time to obtain the pose to draw.
/// RemoteTimestamp is on the sender clock and LocalReceivedAt on the receiver
/// monotonic clock; the two clocks are never assumed synchronized.
/// CaptureAge estimates the network transit time; without it, arrivals anchor
/// the timeline. Offset corrections are bounded so jitter cannot shift it at once.
/// Supply both times as TimeSpans derived from monotonic tick counters.
/// Discontinuities snap: the buffer and correction are cleared and the next
/// sample jumps to the new pose. A snapshot snaps when its implied travel
/// exceeds what MaxSpeed and MaxAngularSpeed allow over the remote interval
/// (plus SnapSlackDistance / SnapAngleSlackDegrees), or after an over-long
/// remote gap. Speeds are in NFM world units per second: a car at full speed
/// covers roughly one hundred units per physics tick at 63 ticks per second.
/// Ordinary corrections instead become a decaying offset, so the drawn pose
/// glides back to the interpolated pose at a bounded rate. Extrapolation uses
/// wheel motion where available and snapshot deltas otherwise, and
/// holds the capped pose after that. Call SnapTo on respawn or teleport and
/// Reset when the car leaves or the race ends. Not thread-safe; own one
/// predictor per remote car on the thread that feeds and samples it.
public sealed class RemotePosePredictor
{
    private struct Entry
    {
        public RemotePose Pose;
        public long RemoteTicks;
        public long MappedLocalTicks;
    }

    private readonly RemotePosePredictorOptions _options;
    private readonly Entry[] _entries;
    private int _start;
    private int _count;
    private long _clockOffsetTicks;
    private bool _hasClockOffset;
    private long _lastRemoteTicks;
    private bool _hasLastRemote;
    private RemotePose _correction;
    private RemotePose _lastDisplayed;
    private RemotePose _lastIdeal;
    private bool _hasSampled;
    private bool _needsCorrection;
    private long _lastSampleLocalTicks;
    private bool _pendingSnapSample;
    private long _interpolationDelayTicks;
    private (fix64 X, fix64 Z)? _horizontalVelocity;
    private (fix64 X, fix64 Z) _velocityStep;
    private (SafeInlineArray4<fix64> X, SafeInlineArray4<fix64> Z) _lastWheels, _previousWheels;
    private fix64 _wheelInterval;
    private long _horizonTicks;

    internal bool PredictWheelSpeeds { get; init; } = true;
    internal bool PredictImpactYaw { get; init; } = true;

    private static readonly fix64 WheelRate = (fix64)Physics.OriginalTps;
    private static readonly fix64 TickRate = (fix64)Physics.TargetTps;

    // Contact runs before Drive. A packet received since the last presentation
    // can refine that tick, but must not advance the remote car by another step.
    private long ContactLead => Math.Clamp(
        _lastSampleLocalTicks - Newest().MappedLocalTicks,
        0,
        _horizonTicks
    );

    internal RemotePose ContactPose(RemotePose shown)
    {
        if (!_hasSampled || _hasImpact || _count < 2 || !_horizontalVelocity.HasValue)
            return shown;

        var lead = ContactLead;
        var last = Newest();

        if (lead <= TimeSpan.TicksPerMillisecond)
            return last.Pose;

        if (!_needsCorrection)
            return _lastIdeal;

        var previous = At(_count - 2);

        return Extrapolate(previous.Pose, last.Pose, last.RemoteTicks - previous.RemoteTicks, lead);
    }

    // Until the owner can have seen the hit, keep the solver's other half off the live car.
    private struct Impact
    {
        public long At;
        public RemotePose Origin;
        public SafeInlineArray4<fix64> X, Z;
        public f64Vector3 Velocity;
        public fix64 YawStep;
        public fix64 TargetX, TargetZ;
        public fix64 TractionStep;
        public bool Grounded;
    }

    private Impact _impact;
    private bool _hasImpact;

    internal void GetContactWheels(ref SafeInlineArray4<fix64> x, ref SafeInlineArray4<fix64> z)
    {
        if (_hasImpact)
        {
            var elapsed = Math.Clamp(_lastSampleLocalTicks - _impact.At, 0, _horizonTicks);
            AdvanceImpact(elapsed, out _, out _, out _, out x, out z);

            return;
        }

        if (!_hasSampled || ContactLead <= TimeSpan.TicksPerMillisecond)
            return;

        // The struck wheel can slow down while the other axle accelerates.
        // Reject abrupt changes: a second impact isn't continuing acceleration.
        if (_wheelInterval > 0 && HasSteadyWheelMotion())
        {
            var lead = Seconds(ContactLead) * TickRate / _wheelInterval;

            for (var i = 0; i < 4; i++)
            {
                x[i] += (_lastWheels.X[i] - _previousWheels.X[i]) * lead;
                z[i] += (_lastWheels.Z[i] - _previousWheels.Z[i]) * lead;
            }

            return;
        }

        if (_velocityStep == default)
            return;
        var scale = Seconds(ContactLead) * TickRate / WheelRate;
        var dx = _velocityStep.X * scale;
        var dz = _velocityStep.Z * scale;

        for (var i = 0; i < 4; i++)
        {
            x[i] += dx;
            z[i] += dz;
        }
    }

    private bool HasSteadyWheelMotion()
    {
        var limit = 8 * _wheelInterval;

        for (var i = 0; i < 4; i++)
        {
            if (fix64.Abs(_lastWheels.X[i] - _previousWheels.X[i]) > limit
                || fix64.Abs(_lastWheels.Z[i] - _previousWheels.Z[i]) > limit)
                return false;
        }

        return true;
    }

    internal void RecordImpact(
        in SafeInlineArray4<fix64> x,
        in SafeInlineArray4<fix64> z,
        fix64 lift,
        CarPhysics remote,
        fix64 grip = default
    )
    {
        if (!_hasSampled || Newest().MappedLocalTicks > _lastSampleLocalTicks + TimeSpan.TicksPerMillisecond)
            return;

        var vy = _hasImpact ? _impact.Velocity.Y : remote.SummedWheelVelocity.Y * fix64.Quarter;
        // Retain steering, but replace the spin already present in the incoming wheel speeds.
        var steering = fix64.Zero;

        if (PredictImpactYaw && _hasImpact)
            steering = _impact.YawStep - remote.WheelYawStep(ref _impact.X, ref _impact.Z);
        else if (PredictImpactYaw && _count >= 2)
        {
            var last = Newest();
            var previous = At(_count - 2);
            var ticks = Seconds(last.RemoteTicks - previous.RemoteTicks) * TickRate;
            steering = RemotePose.AngleDelta(previous.Pose.Xz, last.Pose.Xz) / ticks
                       - remote.WheelYawStep(ref remote.Scx, ref remote.Scz);
        }

        _impact.At = _lastSampleLocalTicks;
        _impact.Origin = _lastDisplayed;
        _impact.X = x;
        _impact.Z = z;
        _impact.Velocity = LimitVelocity(
            CarPhysics.ClampWheelSpeeds(ref _impact.X),
            vy - lift * fix64.Quarter,
            CarPhysics.ClampWheelSpeeds(ref _impact.Z),
            _options.MaxSpeed / (fix64)Physics.OriginalTps
        );

        if (PredictImpactYaw)
        {
            var limit = _options.MaxAngularSpeedDegreesPerSecond / TickRate;
            _impact.YawStep = fix64.Clamp(steering + remote.WheelYawStep(ref _impact.X, ref _impact.Z), -limit, limit);
        }

        var speed = remote.Speed;
        var cosPzy = UMath.Cos(_impact.Origin.Pzy);
        var loose = remote.BadLanding || remote.Wasted || remote.Halted;
        _impact.TargetX = loose ? fix64.Zero : -(speed * UMath.Sin(_impact.Origin.Xz) * cosPzy);
        _impact.TargetZ = loose ? fix64.Zero : speed * UMath.Cos(_impact.Origin.Xz) * cosPzy;
        var tractionGrip = grip.CompareTo(default(fix64)) == 1 ? grip : remote.Stat.Grip;
        if (loose)
            tractionGrip /= (fix64)5;
        _impact.TractionStep = tractionGrip * Physics.PHYSICS_MULTIPLIER_F64;
        _impact.Grounded = remote.Mtouch && lift.CompareTo(default(fix64)) <= 0;
        _hasImpact = true;
    }

    private static fix64 MeanWheel(ref SafeInlineArray4<fix64> wheels)
        => (wheels[0] + wheels[1] + wheels[2] + wheels[3]) * fix64.Quarter;

    private static void MoveToward(ref fix64 value, fix64 target, fix64 step)
    {
        var delta = target - value;
        if (fix64.Abs(delta).CompareTo(step) != 1)
            value = target;
        else
            value += delta.CompareTo(default(fix64)) == 1 ? step : -step;
    }

    private void AdvanceImpact(
        long elapsedTicks,
        out fix64 dx,
        out fix64 dz,
        out fix64 yaw,
        out SafeInlineArray4<fix64> wheelsX,
        out SafeInlineArray4<fix64> wheelsZ
    )
    {
        wheelsX = _impact.X;
        wheelsZ = _impact.Z;
        dx = fix64.Zero;
        dz = fix64.Zero;
        yaw = fix64.Zero;

        var elapsed = Seconds(elapsedTicks);
        yaw = _impact.YawStep * (elapsed * TickRate);

        if (!PredictWheelSpeeds)
        {
            dx = _impact.Velocity.X * (elapsed * WheelRate);
            dz = _impact.Velocity.Z * (elapsed * WheelRate);

            return;
        }

        var remaining = elapsed * TickRate;
        var movement = Physics.PHYSICS_MULTIPLIER_F64;

        while (remaining.CompareTo(default(fix64)) == 1)
        {
            var span = remaining.CompareTo(fix64.One) == 1 ? fix64.One : remaining;
            var meanX = MeanWheel(ref wheelsX);
            var meanZ = MeanWheel(ref wheelsZ);
            dx += meanX * movement * span;
            dz += meanZ * movement * span;

            if (_impact.Grounded)

                for (var i = 0; i < 4; i++)
                {
                    var vx = wheelsX[i];
                    var vz = wheelsZ[i];
                    MoveToward(ref vx, _impact.TargetX, _impact.TractionStep * span);
                    MoveToward(ref vz, _impact.TargetZ, _impact.TractionStep * span);
                    wheelsX[i] = vx;
                    wheelsZ[i] = vz;
                }

            remaining -= span;
        }
    }

    public RemotePosePredictor()
        : this(RemotePosePredictorOptions.Default)
    {
    }

    public RemotePosePredictor(RemotePosePredictorOptions? options)
    {
        var d = RemotePosePredictorOptions.Default;
        var o = options ?? d;
        if (IsAllZero(o))
            o = d;
        o.InterpolationDelay = ClampNonNegative(o.InterpolationDelay);
        o.MaxExtrapolation = ClampNonNegative(o.MaxExtrapolation);
        o.MaxSnapshotGap = PositiveOrDefault(o.MaxSnapshotGap, d.MaxSnapshotGap);
        o.MaxClockOffsetCorrectionPerPush = ClampNonNegative(o.MaxClockOffsetCorrectionPerPush);
        o.MaxSnapshots = Math.Max(2, o.MaxSnapshots);
        o.SnapSlackDistance = PositiveOrDefault(o.SnapSlackDistance, d.SnapSlackDistance);
        o.SnapAngleSlackDegrees = PositiveOrDefault(o.SnapAngleSlackDegrees, d.SnapAngleSlackDegrees);
        o.MaxSpeed = PositiveOrDefault(o.MaxSpeed, d.MaxSpeed);
        o.MaxAngularSpeedDegreesPerSecond = PositiveOrDefault(
            o.MaxAngularSpeedDegreesPerSecond,
            d.MaxAngularSpeedDegreesPerSecond
        );
        o.CorrectionDecaySpeed = PositiveOrDefault(o.CorrectionDecaySpeed, d.CorrectionDecaySpeed);
        o.CorrectionAngleDecayDegreesPerSecond = PositiveOrDefault(
            o.CorrectionAngleDecayDegreesPerSecond,
            d.CorrectionAngleDecayDegreesPerSecond
        );
        _options = o;
        _horizonTicks = o.MaxExtrapolation.Ticks;
        _entries = new Entry[o.MaxSnapshots];
        _interpolationDelayTicks = o.InterpolationDelay.Ticks;
    }

    private static bool IsAllZero(in RemotePosePredictorOptions o)
        => o.MaxSnapshots == 0
           && o.MaxSnapshotGap == TimeSpan.Zero
           && o.MaxExtrapolation == TimeSpan.Zero
           && o.SnapSlackDistance.CompareTo(default(fix64)) == 0
           && o.MaxSpeed.CompareTo(default(fix64)) == 0;

    private static TimeSpan ClampNonNegative(TimeSpan value)
        => value.Ticks.CompareTo(0) == -1 ? TimeSpan.Zero : value;

    private static TimeSpan PositiveOrDefault(TimeSpan value, TimeSpan fallback)
        => value.Ticks.CompareTo(0) == 1 ? value : fallback;

    private static fix64 PositiveOrDefault(fix64 value, fix64 fallback)
        => value.CompareTo(default(fix64)) == 1 ? value : fallback;

    public int BufferedSnapshots => _count;

    public bool HasPose => _count != 0;

    public TimeSpan MaxExtrapolation => _options.MaxExtrapolation;

    public TimeSpan InterpolationDelay
    {
        get => TimeSpan.FromTicks(_interpolationDelayTicks);
        set => _interpolationDelayTicks = Math.Max(0, value.Ticks);
    }

    public RemotePosePushResult Push(in RemotePoseSnapshot snapshot)
    {
        var remoteTicks = snapshot.RemoteTimestamp.Ticks;

        if (_hasLastRemote && remoteTicks.CompareTo(_lastRemoteTicks) != 1)
            return RemotePosePushResult.DuplicateOrOutOfOrder;
        if (_count != 0 && IsDiscontinuity(snapshot, remoteTicks))
            return SnapInternal(snapshot);

        return PushAccepted(snapshot, remoteTicks);
    }

    private bool IsDiscontinuity(in RemotePoseSnapshot snapshot, long remoteTicks)
    {
        var remoteDtTicks = remoteTicks - _lastRemoteTicks;

        if (remoteDtTicks.CompareTo(_options.MaxSnapshotGap.Ticks) == 1)
            return true;
        var dtSeconds = Seconds(remoteDtTicks);
        var last = Newest().Pose;
        var p = snapshot.Pose;
        var allowedDistance = _options.MaxSpeed * dtSeconds + _options.SnapSlackDistance;

        if (PositionDistanceSquared(p, last) > (double)allowedDistance * (double)allowedDistance)
            return true;
        var angleLimit = _options.MaxAngularSpeedDegreesPerSecond * dtSeconds + _options.SnapAngleSlackDegrees;

        if (fix64.Abs(RemotePose.AngleDelta(last.Xz, p.Xz)).CompareTo(angleLimit) == 1)
            return true;
        if (fix64.Abs(RemotePose.AngleDelta(last.Pxy, p.Pxy)).CompareTo(angleLimit) == 1)
            return true;

        return fix64.Abs(RemotePose.AngleDelta(last.Pzy, p.Pzy)).CompareTo(angleLimit) == 1;
    }

    public void SnapTo(in RemotePoseSnapshot snapshot)
    {
        SnapInternal(snapshot);
    }

    public void Reset()
    {
        _start = 0;
        _count = 0;
        _hasClockOffset = false;
        _clockOffsetTicks = 0;
        _hasLastRemote = false;
        _lastRemoteTicks = 0;
        _correction = default;
        _lastDisplayed = default;
        _hasSampled = false;
        _needsCorrection = false;
        _lastSampleLocalTicks = 0;
        _pendingSnapSample = false;
        _hasImpact = false;
        _horizontalVelocity = null;
        _velocityStep = default;
        _wheelInterval = default;
        _horizonTicks = _options.MaxExtrapolation.Ticks;
    }

    private RemotePosePushResult SnapInternal(in RemotePoseSnapshot snapshot)
    {
        Reset();
        _horizontalVelocity = snapshot.HorizontalVelocity;
        _lastWheels = snapshot.Wheels;
        var remoteTicks = snapshot.RemoteTimestamp.Ticks;
        var captureTicks = snapshot.LocalReceivedAt.Ticks - snapshot.CaptureAge.Ticks;
        _clockOffsetTicks = remoteTicks - captureTicks;
        _hasClockOffset = true;
        Append(snapshot.Pose, remoteTicks, captureTicks);
        _lastRemoteTicks = remoteTicks;
        _hasLastRemote = true;
        _pendingSnapSample = true;

        return RemotePosePushResult.Snapped;
    }

    private RemotePosePushResult PushAccepted(in RemotePoseSnapshot snapshot, long remoteTicks)
    {
        var candidateOffset = remoteTicks - (snapshot.LocalReceivedAt.Ticks - snapshot.CaptureAge.Ticks);

        if (!_hasClockOffset)
        {
            _clockOffsetTicks = candidateOffset;
            _hasClockOffset = true;
        }
        else
        {
            var maxStep = _options.MaxClockOffsetCorrectionPerPush.Ticks;
            var delta = Math.Clamp(candidateOffset - _clockOffsetTicks, -maxStep, maxStep);
            _clockOffsetTicks += delta;
        }

        var mappedTicks = remoteTicks - _clockOffsetTicks;

        if (_count != 0)
        {
            var lastMapped = Newest().MappedLocalTicks;
            if (mappedTicks.CompareTo(lastMapped) != 1)
                mappedTicks = lastMapped + 1;
        }

        if (_hasImpact && mappedTicks > _impact.At + TimeSpan.TicksPerMillisecond)
            _hasImpact = false;

        // A live stream already spends part of its prediction budget in transit.
        // Allow one more bounded interval for jitter, never unlimited coasting.
        var max = _options.MaxExtrapolation.Ticks;
        _horizonTicks = snapshot.HorizontalVelocity.HasValue
            ? max + Math.Min(max, snapshot.CaptureAge.Ticks) : max;
        _velocityStep = default;
        _wheelInterval = default;

        if (_horizontalVelocity is { } old && snapshot.HorizontalVelocity is { } current)
        {
            var steps = Seconds(remoteTicks - _lastRemoteTicks) * TickRate;

            if (steps >= fix64.Half && steps <= 4 && (current.X != 0 || current.Z != 0))
            {
                var ax = (current.X - old.X) / steps;
                var az = (current.Z - old.Z) / steps;

                // A crash is a velocity discontinuity, not continuing acceleration.
                if (fix64.Abs(ax) <= 8 * WheelRate && fix64.Abs(az) <= 8 * WheelRate)
                {
                    _velocityStep = (ax, az);
                    if (PredictWheelSpeeds)
                        _wheelInterval = steps;
                }
            }
        }

        if (_wheelInterval > 0)
            _previousWheels = _lastWheels;
        _lastWheels = snapshot.Wheels;
        _horizontalVelocity = snapshot.HorizontalVelocity;
        Append(snapshot.Pose, remoteTicks, mappedTicks);
        _lastRemoteTicks = remoteTicks;
        _hasLastRemote = true;
        _needsCorrection = _hasSampled;

        return RemotePosePushResult.Accepted;
    }

    private void Append(RemotePose pose, long remoteTicks, long mappedLocalTicks)
    {
        var entry = new Entry { Pose = pose, RemoteTicks = remoteTicks, MappedLocalTicks = mappedLocalTicks };

        if (_count == _entries.Length)
        {
            _entries[_start] = entry;
            _start = (_start + 1) % _entries.Length;
        }
        else
        {
            _entries[(_start + _count) % _entries.Length] = entry;
            _count++;
        }
    }

    private Entry At(int chronologicalIndex)
        => _entries[(_start + chronologicalIndex) % _entries.Length];

    private Entry Newest() => At(_count - 1);

    private static double PositionDistanceSquared(RemotePose a, RemotePose b)
    {
        var dx = (double)a.X - (double)b.X;
        var dy = (double)a.Y - (double)b.Y;
        var dz = (double)a.Z - (double)b.Z;

        return dx * dx + dy * dy + dz * dz;
    }

    private static RemotePose DisplayedMinusIdeal(RemotePose displayed, RemotePose ideal)
        => new(
            displayed.X - ideal.X,
            displayed.Y - ideal.Y,
            displayed.Z - ideal.Z,
            RemotePose.WrapAngleDegrees(displayed.Xz - ideal.Xz),
            RemotePose.WrapAngleDegrees(displayed.Pxy - ideal.Pxy),
            RemotePose.WrapAngleDegrees(displayed.Pzy - ideal.Pzy)
        );

    private RemotePose CapCorrection(RemotePose correction)
    {
        var lengthSquared = correction.X * correction.X + correction.Y * correction.Y + correction.Z * correction.Z;
        var limit = _options.MaxSpeed * Seconds(_options.MaxExtrapolation.Ticks) + _options.SnapSlackDistance;
        var limitSquared = limit * limit;

        if (lengthSquared.CompareTo(limitSquared) == 1)
        {
            var length = fix64.Sqrt(lengthSquared);
            var scale = length.CompareTo(default(fix64)) == 0 ? (fix64)0 : limit / length;
            correction = new RemotePose(
                correction.X * scale,
                correction.Y * scale,
                correction.Z * scale,
                correction.Xz,
                correction.Pxy,
                correction.Pzy
            );
        }

        var angleLimit = _options.MaxAngularSpeedDegreesPerSecond * Seconds(_options.MaxExtrapolation.Ticks)
                         + _options
            .SnapAngleSlackDegrees;

        return new RemotePose(
            correction.X,
            correction.Y,
            correction.Z,
            fix64.Clamp(correction.Xz, -angleLimit, angleLimit),
            fix64.Clamp(correction.Pxy, -angleLimit, angleLimit),
            fix64.Clamp(correction.Pzy, -angleLimit, angleLimit)
        );
    }

    private static fix64 Seconds(long ticks) => (fix64)ticks / (fix64)TimeSpan.TicksPerSecond;

    private bool TryComputeIdeal(long localTicks, out RemotePose pose, out RemotePoseSampleKind kind)
    {
        pose = default;
        kind = RemotePoseSampleKind.Held;

        if (_count == 0)
            return false;
        var renderTicks = localTicks - _interpolationDelayTicks;
        var first = At(0);
        var last = Newest();

        if (renderTicks.CompareTo(first.MappedLocalTicks) == -1)
        {
            pose = first.Pose;

            return true;
        }

        if (renderTicks.CompareTo(last.MappedLocalTicks) != -1)
        {
            var beyondTicks = renderTicks - last.MappedLocalTicks;
            kind = beyondTicks == 0 ? RemotePoseSampleKind.Interpolated : RemotePoseSampleKind.Extrapolated;

            if (_count == 1)
            {
                pose = last.Pose;
                kind = beyondTicks == 0 ? RemotePoseSampleKind.Interpolated : RemotePoseSampleKind.Held;

                return true;
            }

            var cappedTicks = Math.Min(beyondTicks, _horizonTicks);
            if (beyondTicks > _horizonTicks)
                kind = RemotePoseSampleKind.ExtrapolationCapped;
            var previous = At(_count - 2);
            var remoteDtTicks = last.RemoteTicks - previous.RemoteTicks;

            if (remoteDtTicks.CompareTo(0) != 1)
            {
                pose = last.Pose;

                return true;
            }

            pose = Extrapolate(previous.Pose, last.Pose, remoteDtTicks, cappedTicks);

            return true;
        }

        var i = _count - 2;
        while (i != -1 && At(i).MappedLocalTicks.CompareTo(renderTicks) == 1)
            i--;

        if (i == -1)
        {
            pose = first.Pose;
            kind = RemotePoseSampleKind.Held;

            return true;
        }

        var a = At(i);
        var b = At(i + 1);
        var spanTicks = b.MappedLocalTicks - a.MappedLocalTicks;
        var alpha = spanTicks.CompareTo(0) == 1
            ? (fix64)(renderTicks - a.MappedLocalTicks) / (fix64)spanTicks
            : (fix64)0;
        pose = new RemotePose(
            a.Pose.X + (b.Pose.X - a.Pose.X) * alpha,
            a.Pose.Y + (b.Pose.Y - a.Pose.Y) * alpha,
            a.Pose.Z + (b.Pose.Z - a.Pose.Z) * alpha,
            RemotePose.AngleDelta(a.Pose.Xz, b.Pose.Xz) * alpha + a.Pose.Xz,
            RemotePose.AngleDelta(a.Pose.Pxy, b.Pose.Pxy) * alpha + a.Pose.Pxy,
            RemotePose.AngleDelta(a.Pose.Pzy, b.Pose.Pzy) * alpha + a.Pose.Pzy
        ).WithWrappedAngles();
        kind = RemotePoseSampleKind.Interpolated;

        return true;
    }

    private static f64Vector3 LimitVelocity(fix64 x, fix64 y, fix64 z, fix64 limit)
    {
        // Squared wheel speeds in units/second can exceed the fixed-point range.
        var squared = (double)x * (double)x + (double)y * (double)y + (double)z * (double)z;
        var velocity = new f64Vector3(x, y, z);

        return squared > (double)limit * (double)limit
            ? velocity * (fix64)((double)limit / Math.Sqrt(squared))
            : velocity;
    }

    private RemotePose Extrapolate(RemotePose previous, RemotePose last, long remoteDtTicks, long cappedTicks)
    {
        var dtSeconds = Seconds(remoteDtTicks);
        var vx = _horizontalVelocity?.X ?? (last.X - previous.X) / dtSeconds;
        var vy = (last.Y - previous.Y) / dtSeconds;
        var vz = _horizontalVelocity?.Z ?? (last.Z - previous.Z) / dtSeconds;
        var extraSeconds = Seconds(cappedTicks);
        // Drive moves on the current wheels, then applies traction for the next tick.
        var meanStep = fix64.Max(0, extraSeconds * TickRate - 1) * fix64.Half;
        var velocity = LimitVelocity(
            vx + _velocityStep.X * meanStep,
            vy,
            vz + _velocityStep.Z * meanStep,
            _options.MaxSpeed
        );

        var maxAngular = _options.MaxAngularSpeedDegreesPerSecond;
        var wxz = fix64.Clamp(RemotePose.AngleDelta(previous.Xz, last.Xz) / dtSeconds, -maxAngular, maxAngular);
        var wpxy = fix64.Clamp(RemotePose.AngleDelta(previous.Pxy, last.Pxy) / dtSeconds, -maxAngular, maxAngular);
        var wpzy = fix64.Clamp(RemotePose.AngleDelta(previous.Pzy, last.Pzy) / dtSeconds, -maxAngular, maxAngular);

        return new RemotePose(
            last.X + velocity.X * extraSeconds,
            last.Y + velocity.Y * extraSeconds,
            last.Z + velocity.Z * extraSeconds,
            last.Xz + wxz * extraSeconds,
            last.Pxy + wpxy * extraSeconds,
            last.Pzy + wpzy * extraSeconds
        ).WithWrappedAngles();
    }

    public bool TrySampleTick(BackendCar car, TimeSpan now, out RemotePose pose, out RemotePoseSampleKind kind)
    {
        // Several fixed ticks can run in one render frame. Advance each by one step
        // and slew small scheduling errors instead of replaying the frame's timestamp.
        if (_hasSampled)
        {
            var step = TimeSpan.TicksPerSecond / (long)Physics.TargetTps;
            var next = _lastSampleLocalTicks + step;
            var drift = now.Ticks - next;
            if (Math.Abs(drift) <= 4 * step)
                now = TimeSpan.FromTicks(next + drift / 32);
        }

        if (!TrySample(now, out pose, out kind))
            return false;

        car.RemotePrediction = this;
        car.RemoteCollisionPose = pose;

        return true;
    }

    public bool TrySample(TimeSpan localNow, out RemotePose pose, out RemotePoseSampleKind kind)
    {
        pose = default;
        kind = RemotePoseSampleKind.Held;

        if (_count == 0)
            return false;
        var nowTicks = localNow.Ticks;

        if (_needsCorrection)
        {
            // Rebase once per batch. If every packet arrives past the horizon,
            // preserve one step of travel into the new cap instead of treating
            // the car's entire motion as an error to be smoothed away.
            var end = Newest().MappedLocalTicks + _interpolationDelayTicks + _horizonTicks;
            var previous = _lastSampleLocalTicks;
            if (nowTicks > end && nowTicks > previous)
                previous = end - Math.Min(nowTicks - previous, _options.MaxExtrapolation.Ticks);

            if (TryComputeIdeal(previous, out var revised, out _))
                _correction = CapCorrection(DisplayedMinusIdeal(_lastDisplayed, revised));
            _needsCorrection = false;
        }

        if (_hasSampled && nowTicks > _lastSampleLocalTicks)
            _correction = DecayCorrection(_correction, Seconds(nowTicks - _lastSampleLocalTicks));

        if (!TryComputeIdeal(nowTicks, out var ideal, out kind))
            return false;

        if (_pendingSnapSample)
        {
            kind = RemotePoseSampleKind.Snapped;
            _pendingSnapSample = false;
        }

        pose = new RemotePose(
            ideal.X + _correction.X,
            ideal.Y + _correction.Y,
            ideal.Z + _correction.Z,
            ideal.Xz + _correction.Xz,
            ideal.Pxy + _correction.Pxy,
            ideal.Pzy + _correction.Pzy
        ).WithWrappedAngles();

        if (_hasImpact)
        {
            var elapsed = Math.Clamp(nowTicks - _impact.At, 0, _horizonTicks);
            AdvanceImpact(elapsed, out var dx, out var dz, out var yaw, out _, out _);
            var offsetY = _impact.Velocity.Y * (Seconds(elapsed) * (fix64)Physics.OriginalTps);
            pose = new RemotePose(
                _impact.Origin.X + dx,
                _impact.Origin.Y + offsetY,
                _impact.Origin.Z + dz,
                PredictImpactYaw
                    ? RemotePose.WrapAngleDegrees(_impact.Origin.Xz + yaw)
                    : pose.Xz,
                pose.Pxy,
                pose.Pzy
            );
        }

        _lastIdeal = ideal;
        _lastDisplayed = pose;
        _hasSampled = true;
        _lastSampleLocalTicks = nowTicks;

        return true;
    }

    private RemotePose DecayCorrection(RemotePose correction, fix64 dtSeconds)
    {
        var lengthSquared = correction.X * correction.X + correction.Y * correction.Y + correction.Z * correction.Z;
        // Correct a fraction of the error, not a fixed distance that erases
        // small packet jitter in one tick. Keep the speed limit for large misses.
        var fraction = fix64.Min(fix64.One, dtSeconds * 16);
        var step = _options.CorrectionDecaySpeed * dtSeconds;
        var x = correction.X;
        var y = correction.Y;
        var z = correction.Z;

        if (lengthSquared.CompareTo(default(fix64)) != 0)
        {
            var length = fix64.Sqrt(lengthSquared);

            var scale = fix64.One - (step >= length * fraction ? fraction : step / length);
            x *= scale;
            y *= scale;
            z *= scale;
        }

        var angleStep = _options.CorrectionAngleDecayDegreesPerSecond * dtSeconds;

        return new RemotePose(
            x,
            y,
            z,
            correction.Xz - fix64.Clamp(correction.Xz * fraction, -angleStep, angleStep),
            correction.Pxy - fix64.Clamp(correction.Pxy * fraction, -angleStep, angleStep),
            correction.Pzy - fix64.Clamp(correction.Pzy * fraction, -angleStep, angleStep)
        );
    }
}
