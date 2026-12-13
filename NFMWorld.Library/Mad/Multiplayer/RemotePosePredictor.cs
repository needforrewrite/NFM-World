using NFMWorldLibrary.Multiplayer;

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

    public static RemotePoseSnapshot FromCarFrame(in CarFrame frame, TimeSpan remoteTimestamp, TimeSpan localReceivedAt)
        => new(RemotePose.FromCarFrame(frame), remoteTimestamp, localReceivedAt);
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
/// the last two snapshots, with velocity and duration both capped, and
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
    private bool _hasSampled;
    private long _lastSampleLocalTicks;
    private bool _pendingSnapSample;
    private long _interpolationDelayTicks;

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

        return PushAccepted(snapshot, remoteTicks, seekCorrection: true);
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
        _lastSampleLocalTicks = 0;
        _pendingSnapSample = false;
    }

    private RemotePosePushResult SnapInternal(in RemotePoseSnapshot snapshot)
    {
        _start = 0;
        _count = 0;
        _correction = default;
        _lastDisplayed = default;
        _hasSampled = false;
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

    private RemotePosePushResult PushAccepted(in RemotePoseSnapshot snapshot, long remoteTicks, bool seekCorrection)
    {
        var wasSampled = seekCorrection && _hasSampled && _count != 0;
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

        Append(snapshot.Pose, remoteTicks, mappedTicks);
        _lastRemoteTicks = remoteTicks;
        _hasLastRemote = true;
        if (wasSampled && TryComputeIdeal(_lastSampleLocalTicks, out var idealAfter, out _))
            _correction = CapCorrection(DisplayedMinusIdeal(_lastDisplayed, idealAfter));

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

            var cappedTicks = Math.Min(beyondTicks, _options.MaxExtrapolation.Ticks);
            if (beyondTicks.CompareTo(_options.MaxExtrapolation.Ticks) == 1)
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

    private RemotePose Extrapolate(RemotePose previous, RemotePose last, long remoteDtTicks, long cappedTicks)
    {
        var dtSeconds = Seconds(remoteDtTicks);
        var vx = (last.X - previous.X) / dtSeconds;
        var vy = (last.Y - previous.Y) / dtSeconds;
        var vz = (last.Z - previous.Z) / dtSeconds;
        var speedSquared = vx * vx + vy * vy + vz * vz;
        var maxSpeed = _options.MaxSpeed;

        if (speedSquared.CompareTo(maxSpeed * maxSpeed) == 1)
        {
            var scale = maxSpeed / fix64.Sqrt(speedSquared);
            vx *= scale;
            vy *= scale;
            vz *= scale;
        }

        var maxAngular = _options.MaxAngularSpeedDegreesPerSecond;
        var wxz = fix64.Clamp(RemotePose.AngleDelta(previous.Xz, last.Xz) / dtSeconds, -maxAngular, maxAngular);
        var wpxy = fix64.Clamp(RemotePose.AngleDelta(previous.Pxy, last.Pxy) / dtSeconds, -maxAngular, maxAngular);
        var wpzy = fix64.Clamp(RemotePose.AngleDelta(previous.Pzy, last.Pzy) / dtSeconds, -maxAngular, maxAngular);
        var extraSeconds = Seconds(cappedTicks);

        return new RemotePose(
            last.X + vx * extraSeconds,
            last.Y + vy * extraSeconds,
            last.Z + vz * extraSeconds,
            last.Xz + wxz * extraSeconds,
            last.Pxy + wpxy * extraSeconds,
            last.Pzy + wpzy * extraSeconds
        ).WithWrappedAngles();
    }

    public bool TrySample(TimeSpan localNow, out RemotePose pose, out RemotePoseSampleKind kind)
    {
        pose = default;
        kind = RemotePoseSampleKind.Held;

        if (_count == 0)
            return false;
        var nowTicks = localNow.Ticks;
        if (_hasSampled && nowTicks.CompareTo(_lastSampleLocalTicks) == 1)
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
        _lastDisplayed = pose;
        _hasSampled = true;
        _lastSampleLocalTicks = nowTicks;

        return true;
    }

    private RemotePose DecayCorrection(RemotePose correction, fix64 dtSeconds)
    {
        var lengthSquared = correction.X * correction.X + correction.Y * correction.Y + correction.Z * correction.Z;
        var step = _options.CorrectionDecaySpeed * dtSeconds;
        var x = correction.X;
        var y = correction.Y;
        var z = correction.Z;

        if (lengthSquared.CompareTo(default(fix64)) != 0)
        {
            var length = fix64.Sqrt(lengthSquared);

            if (step.CompareTo(length) != -1)
            {
                x = (fix64)0;
                y = (fix64)0;
                z = (fix64)0;
            }
            else
            {
                var scale = (length - step) / length;
                x *= scale;
                y *= scale;
                z *= scale;
            }
        }

        var angleStep = _options.CorrectionAngleDecayDegreesPerSecond * dtSeconds;

        return new RemotePose(
            x,
            y,
            z,
            MoveTowardZero(correction.Xz, angleStep),
            MoveTowardZero(correction.Pxy, angleStep),
            MoveTowardZero(correction.Pzy, angleStep)
        );
    }

    private static fix64 MoveTowardZero(fix64 value, fix64 step)
    {
        if (fix64.Abs(value).CompareTo(step) != 1)
            return (fix64)0;

        return value.CompareTo(default(fix64)) == 1 ? value - step : value + step;
    }
}
