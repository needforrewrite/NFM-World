using FixedMathSharp;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.FixedMath;
using TightPack;

namespace NFMWorldLibrary.Navigation;

[TightPackable(GenerateType.VersionTolerant)]
internal sealed partial class AirLinkResult
{
    [TightPackOrder(0)] public bool Success;
    [TightPackOrder(1)] public double Lo;
    [TightPackOrder(15)] public double Hi;
    [TightPackOrder(2)] public bool Stunt;
    [TightPackOrder(3)] public List<(float X, float Y, float Z)> Arc = [];
    [TightPackOrder(4)] public bool HasApproach;
    [TightPackOrder(5)] public bool Boost;
    [TightPackOrder(6)] public bool SustainBoost;
    [TightPackOrder(7)] public int FirstTouchdownOwner = -1;
    [TightPackOrder(8)] public int WrongOwnerTouchdown = -1;
    [TightPackOrder(9)] public float LeadX;
    [TightPackOrder(16)] public float LeadY;
    [TightPackOrder(17)] public float LeadZ;
    [TightPackOrder(10)] public double LeadTanX;
    [TightPackOrder(18)] public double LeadTanZ;
    [TightPackOrder(11)] public float ArcSpeed;
    [TightPackOrder(12)] public List<(float X, float Y, float Z)> Path = [];
    [TightPackOrder(13)] public List<float> PathSpeed = [];
    [TightPackOrder(14)] public double Altitude;
}

internal readonly record struct JumpCacheKey(
    string Model,
    (fix64 X, fix64 Y, fix64 Z) Lip,
    int OwnerIndex,
    int Power,
    int LandingOwnerIndex,
    (fix64 X, fix64 Y, fix64 Z) Point,
    fix64 DX,
    fix64 DZ
)
{
    // The model is left out: hashing its long identity costs more than the odd collision.
    public override int GetHashCode()
        => HashCode.Combine(Lip.X.rawValue, Lip.Z.rawValue, Point.X.rawValue, Point.Z.rawValue, OwnerIndex, Power);

    /// <summary>The key saved aircheck banks use; changing it orphans every stored bank.</summary>
    public override string ToString()
        => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"air:{Model}:{Lip.X.rawValue},{Lip.Y.rawValue},{Lip.Z.rawValue}:{OwnerIndex}:{Power}:{LandingOwnerIndex}:{Point.X.rawValue},{Point.Y.rawValue},{Point.Z.rawValue}:{DX.rawValue},{DZ.rawValue}"
        );
}

internal static class NavigationProbe
{
    public static JumpCacheKey JumpKey(
        BackendStage stage,
        BackendCar template,
        (fix64 X, fix64 Y, fix64 Z) lip,
        NavigationDriver.LaunchCandidate landing,
        double? powerOverride = null
    )
    {
        var model = stage.Navigation.AirModelKey(template.Rad);
        var power = powerOverride ?? ProbePower(template);

        return new JumpCacheKey(
            model,
            lip,
            landing.OwnerIndex,
            (int)Math.Round(power, MidpointRounding.AwayFromZero),
            landing.LandingOwnerIndex,
            landing.Point,
            landing.DX,
            landing.DZ
        );
    }

    private static double ProbePower(BackendCar car)
        => ProbePowerAt((double)car.CarPhysics.Power, 0);

    public static double ProbePowerAt(double livePower, double reserve)
        => Math.Max(40.0, Math.Floor(Math.Max(0.0, livePower - reserve) / 5.0) * 5.0);

    public static bool TryGetCachedJump(
        BackendStage stage,
        BackendCar template,
        (fix64 X, fix64 Y, fix64 Z) lip,
        NavigationDriver.LaunchCandidate landing,
        double livePower,
        out AirLinkResult result,
        out double probePower
    )
    {
        result = NoJump;
        probePower = 40;

        if (!stage.Navigation.AirLanes.TryGetValue(JumpKey(stage, template, lip, landing, 0), out var lane))
            return false;

        for (var step = Math.Min((int)(Math.Max(40.0, livePower) / 5.0), PowerSteps - 1); step >= 8; step--)
        {
            if (lane[step] is { Success: true } cached)
            {
                result = cached;
                probePower = step * 5;

                return true;
            }
        }

        return false;
    }

    public static bool TryGetCachedJump(BackendStage stage, in JumpCacheKey key, out AirLinkResult result)
    {
        if (stage.Navigation.AirCache.TryGetValue(key, out var cached))
        {
            result = cached;

            return true;
        }

        result = NoJump;

        return false;
    }

    // Power runs to about 98, in steps of five.
    private const int PowerSteps = 24;
    private static readonly AirLinkResult NoJump = new();

    public static void StoreCachedJump(BackendStage stage, in JumpCacheKey key, AirLinkResult result)
    {
        stage.Navigation.AirCache[key] = result;

        if (key.Power % 5 != 0 || key.Power / 5 >= PowerSteps)
            return;
        var laneKey = key with { Power = 0 };
        if (!stage.Navigation.AirLanes.TryGetValue(laneKey, out var lane))
            stage.Navigation.AirLanes.Add(laneKey, lane = new AirLinkResult?[PowerSteps]);
        lane[key.Power / 5] = result;
    }

    // Shared steering primitive for probe trials and the live driver.
    public static (bool Up, bool Down, bool Left, bool Right, bool Handb) TrackSample(
        BackendCar car,
        fix64 targetX,
        fix64 targetZ,
        double desiredSpeed,
        bool airborne,
        NavProfile? profile = null
    )
    {
        var mad = car.CarPhysics;
        var sp = (double)mad.Speed;
        var absSp = Math.Abs(sp);
        var hdg = NavigationDriver.HeadingDeg(car);
        var dxT = (double)(targetX - car.Position.X);
        var dzT = (double)(targetZ - car.Position.Z);
        var aim = Math.Atan2(dzT, dxT) * 180 / Math.PI - 90;
        var off = aim - hdg;
        while (off <= -180)
            off += 360;
        while (off > 180)
            off -= 360;
        var prof = profile ?? ProfileFor(car);
        var distT = Math.Sqrt(dxT * dxT + dzT * dzT);
        var horizon = absSp > 1 ? Math.Max(4.0, distT / Math.Max(absSp * prof.DispPerStat, 0.001)) : 12.0;
        var i21 = absSp > 1 ? Math.Max(5.0, Math.Floor(3600.0 / (absSp * absSp))) : 1e6;
        var tickRate = (double)Physics.PHYSICS_MULTIPLIER_F64;
        var maxWheel = Math.Max(1.0, (double)car.Stats.TurnRadius);
        var wantWheel = Math.Abs(off) <= 3 ? 0 : Math.Clamp(
            off * i21 / (horizon * Math.Max(tickRate, 0.001)),
            -maxWheel,
            maxWheel
        );
        var wheel = (double)car.TurningWheelAngle.Xz.Degrees;
        var left = wantWheel > 0.01 && wheel <= wantWheel;
        var right = wantWheel < -0.01 && wheel >= wantWheel;
        var up = absSp < desiredSpeed;
        var down = !airborne && absSp > desiredSpeed * 1.05 && absSp > 2;

        return (up, down, left, right, false);
    }

    public static bool ValidateJump(
        BackendStage stage,
        BackendCar template,
        (fix64 X, fix64 Y, fix64 Z) lip,
        NavigationDriver.LaunchCandidate landing,
        out List<(float X, float Y, float Z)> arc,
        out double lo,
        out double hi,
        out bool stunt
    )
    {
        var session = new VJumpSession(stage, template, lip, landing);
        session.Advance(int.MaxValue);
        arc = session.Result.Arc;
        lo = session.Result.Lo;
        hi = session.Result.Hi;
        stunt = session.Result.Stunt;

        return session.Result.Success;
    }

    internal sealed class VJumpSession
    {
        private sealed class Trial
        {
            public List<(double X, double Y, double Z)> Pts = [];
            public List<double> Want = [];
            public double TanX, TanZ;
            public double Speed;
            public string Name = "";
            public bool Boost;
            public bool SustainBoost;
            public bool AltitudeHold;
            public double Altitude;
            public double Cap;
            public bool Sweep;
        }

        public readonly List<string> Trace = [];

        private readonly BackendStage _stage;
        private readonly BackendCar _template;
        private readonly (fix64 X, fix64 Y, fix64 Z) _lip;
        private readonly NavigationDriver.LaunchCandidate _landing;
        private readonly double _top;
        private readonly double _dirX, _dirZ;
        private readonly JumpCacheKey _key;
        private readonly double _probePower;
        private readonly List<Trial> _trials = [];
        private int _trialIndex = -1;
        private BackendCar? _car;
        private NavProfile? _profile;
        private int _tick;
        private bool _wasGrounded = true;
        private int _airTicks, _landedTicks, _ticksSinceAir, _wrongTicks;
        private bool _touchdownChecked;

        // A checkpoint hanging over the flight line must be flown through, not just landed past.
        private readonly StageObject? _airGate;
        private readonly bool _elevatedGate;

        // A checkpoint on the landing ramp is crossed by rolling up it after touchdown.
        private readonly StageObject? _rollGate;
        private bool _gateCrossed;
        private bool _tookOff;
        private int _takeoffOwner = -99;
        private readonly List<f64Vector3> _groundTrack = [];
        private fix64 _prevX, _prevZ;
        private double _crestSpeed = -1;
        private double _takeoffCrest = -1;
        private int _idx;
        private bool _boostTrialsAdded;
        private bool _altitudeTrialsAdded;
        private bool _sweepQueued;
        private readonly Queue<double> _sweepCaps = new();
        private Trial? _sweepSource;
        private List<(float X, float Y, float Z)> _arc = [];

        public bool Done { get; private set; }
        public AirLinkResult Result { get; } = new();
        public JumpCacheKey Key => _key;
        public bool Matches((fix64 X, fix64 Y, fix64 Z) lip, NavigationDriver.LaunchCandidate landing)
            => _lip.X == lip.X
               && _lip.Y == lip.Y
               && _lip.Z == lip.Z
               && _landing.OwnerIndex == landing.OwnerIndex
               && _landing.LandingOwnerIndex == landing.LandingOwnerIndex
               && _landing.Point.X == landing.Point.X
               && _landing.Point.Z == landing.Point.Z;

        public VJumpSession(
            BackendStage stage,
            BackendCar template,
            (fix64 X, fix64 Y, fix64 Z) lip,
            NavigationDriver.LaunchCandidate landing,
            double? probePower = null
        )
        {
            _stage = stage;
            _template = template;
            _lip = lip;
            _landing = landing;
            _probePower = probePower ?? ProbePower(template);
            _key = JumpKey(stage, template, lip, landing, _probePower);
            _top = Math.Abs((double)template.Stats.Swits[2]);
            if (_top <= 0)
                _top = 2500;
            var dl = Math.Sqrt((double)landing.DX * (double)landing.DX + (double)landing.DZ * (double)landing.DZ);

            if (dl < 1e-6)
            {
                Done = true;

                return;
            }

            _dirX = (double)landing.DX / dl;
            _dirZ = (double)landing.DZ / dl;
            _airGate = FindAirGate(stage, lip, landing, _dirX, _dirZ);
            _rollGate = _airGate is null ? FindRollGate(stage, lip, landing, _dirX, _dirZ) : null;

            foreach (var gate in stage.Checkpoints)
            {
                if (World.Ground - gate.Position.Y > 1200)
                {
                    _elevatedGate = true;

                    break;
                }
            }

            if (TryGetCachedJump(stage, _key, out var cached))
            {
                Result = cached;
                Done = true;
            }
        }

        /// <summary>
        /// An elevated checkpoint on the flight line must be crossed even if the landing is at gate height.
        /// </summary>
        internal static StageObject? FindAirGate(
            BackendStage stage,
            (fix64 X, fix64 Y, fix64 Z) lip,
            NavigationDriver.LaunchCandidate landing,
            double dirX,
            double dirZ
        )
        {
            foreach (var gate in LineGates(stage, lip, landing, dirX, dirZ))
                if (!OnLandingSurface(stage, landing, gate))
                    return gate;

            return null;
        }

        private static StageObject? FindRollGate(
            BackendStage stage,
            (fix64 X, fix64 Y, fix64 Z) lip,
            NavigationDriver.LaunchCandidate landing,
            double dirX,
            double dirZ
        )
        {
            foreach (var gate in LineGates(stage, lip, landing, dirX, dirZ))
                if (OnLandingSurface(stage, landing, gate))
                    return gate;

            return null;
        }

        private static IEnumerable<StageObject> LineGates(
            BackendStage stage,
            (fix64 X, fix64 Y, fix64 Z) lip,
            NavigationDriver.LaunchCandidate landing,
            double dirX,
            double dirZ
        )
        {
            var landAlong = (double)(landing.Point.X - lip.X) * dirX + (double)(landing.Point.Z - lip.Z) * dirZ;

            foreach (var gate in stage.Checkpoints)
            {
                var gx = (double)(gate.Position.X - lip.X);
                var gz = (double)(gate.Position.Z - lip.Z);
                var along = gx * dirX + gz * dirZ;
                var lateral = Math.Abs(gx * dirZ - gz * dirX);

                if (along > 0
                    && along < landAlong + 5000
                    && lateral < 1500
                    && (landing.Point.Y - gate.Position.Y > 300 || World.Ground - gate.Position.Y > 1200))
                    yield return gate;
            }
        }

        private static bool OnLandingSurface(
            BackendStage stage,
            NavigationDriver.LaunchCandidate landing,
            StageObject gate
        )
            => stage.Navigation.TryGetSupportNear(gate.Position.X, gate.Position.Z, gate.Position.Y, out var support)
               && !support.Blocked
               && support.OwnerIndex == landing.LandingOwnerIndex
               && fix64.Abs(support.Y - gate.Position.Y) <= 450;

        public void Advance(int maxTicks)
        {
            for (var i = 0; i < maxTicks && !Done; i++)
                StepOnce();
            if (Done)
                StoreCachedJump(_stage, _key, Result);
        }

        private void StepOnce()
        {
            if (_trials.Count == 0)
                BuildTrials();

            if (_car is null)
            {
                if (!StartTrial())
                    NextTrial();

                return;
            }

            TickTrial();
        }

        private void NextTrial()
        {
            if (_car is not null && _trialIndex >= 0 && _trialIndex < _trials.Count)
            {
                var supTxt = "none";
                if (_stage.Navigation.TryGetSupportNear(
                    _car.Position.X,
                    _car.Position.Z,
                    _car.Position.Y + _car.GroundAt,
                    out var fs
                ))
                    supTxt = $"{fs.OwnerIndex}{(fs.Blocked ? "B" : "")}@{fs.Y:0}";
                Trace
                    .Add(
                        $"{_trials[_trialIndex].Name} fail t{_tick} idx{_idx}/{_trials[_trialIndex].Pts.Count} pos={(double)_car.Position.X:0},{(double)_car.Position.Y:0},{(double)_car.Position.Z:0} sp={(double)_car.CarPhysics.Speed:0} crest={_crestSpeed:0} air={_airTicks} gnd={_wasGrounded} td={_touchdownChecked} landed={_landedTicks} since={_ticksSinceAir} sup={supTxt} want={_landing.LandingOwnerIndex}"
                    );
            }

            var failedSweep = _trialIndex >= 0 && _trialIndex < _trials.Count && _trials[_trialIndex].Sweep;
            _car = null;
            _arc = [];

            if (failedSweep)
            {
                // The slower entry no longer lands: the window already found stands.
                Done = true;

                return;
            }

            _trialIndex++;

            if (_trialIndex >= _trials.Count && !_boostTrialsAdded && _landing.Point.Y < _lip.Y)
            {
                _boostTrialsAdded = true;
                var boostTrials = new List<Trial>();

                // Reaching deck height early doesn't guarantee clearing its leading edge.
                for (var pass = 0; pass < 2; pass++)
                {
                    foreach (var src in _trials)
                    {
                        boostTrials.Add(new Trial
                        {
                            TanX = src.TanX, TanZ = src.TanZ, Speed = src.Speed,
                            Name = src.Name + (pass == 0 ? "boost" : "sustain"),
                            Boost = true, SustainBoost = pass == 1, Pts = src.Pts, Want = src.Want
                        });
                    }
                }

                _trials.AddRange(boostTrials);
            }

            if (_trialIndex >= _trials.Count
                && !_altitudeTrialsAdded
                && (_elevatedGate || (_airGate ?? _rollGate) is not null)
                && _landing.Point.Y < _lip.Y
                && (double)_template.Stats.Airc < 50)
            {
                _altitudeTrialsAdded = true;
                var source = _trials[0];

                foreach (var offset in new[] { -300.0, -400.0, -500.0 })
                {
                    _trials.Add(
                        new Trial
                        {
                            TanX = source.TanX, TanZ = source.TanZ, Speed = source.Speed,
                            Name = source.Name + $"alt{offset:0}",
                            Boost = true, AltitudeHold = true,
                            Altitude = (double)_landing.Point.Y + offset,
                            Pts = source.Pts, Want = source.Want
                        }
                    );
                }
            }

            if (_trialIndex >= _trials.Count)
            {
                Result.Success = false;
                Done = true;
            }
        }

        private bool InBounds(double x, double z, double margin = 250)
        {
            var nav = _stage.Navigation;

            return x >= (double)nav.MinX + margin
                   && x <= (double)nav.MaxX - margin
                   && z >= (double)nav.MinZ + margin
                   && z <= (double)nav.MaxZ - margin;
        }

        private bool SupportAt(double x, double z, double refY, out double sy)
        {
            var nav = _stage.Navigation;
            sy = refY;

            if (!InBounds(x, z))
                return false;
            var best = double.MaxValue;
            var found = false;

            foreach (var s in nav.ProbeSupportsAt((fix64)x, (fix64)z))
            {
                if (s.Blocked)
                    continue;
                var d = Math.Abs((double)s.Y - refY);

                if (d < best)
                {
                    best = d;
                    sy = (double)s.Y;
                    found = true;
                }
            }

            return found;
        }

        private bool TryAddSamples(
            Trial trial,
            double ax,
            double az,
            double ay,
            double bx,
            double bz,
            double by,
            double want,
            double spacing
        )
        {
            var len = Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));

            if (len < 1)
                return false;
            var n = Math.Max(1, (int)Math.Ceiling(len / spacing));

            for (var k = 1; k <= n; k++)
            {
                var t = k / (double)n;
                var x = ax + (bx - ax) * t;
                var z = az + (bz - az) * t;
                var expectY = ay + (by - ay) * t;

                if (!SupportAt(x, z, expectY, out var sy) || Math.Abs(sy - expectY) > 900)
                    return false;
                var px = trial.Pts.Count > 0 ? trial.Pts[^1].X : ax;
                var pz = trial.Pts.Count > 0 ? trial.Pts[^1].Z : az;
                var py = trial.Pts.Count > 0 ? trial.Pts[^1].Y : ay;

                if (!_stage.Navigation.StepClear((fix64)px, (fix64)pz, (fix64)py, (fix64)x, (fix64)z, (fix64)sy))
                    return false;
                trial.Pts.Add((x, sy, z));
                trial.Want.Add(want);
            }

            return true;
        }

        private void BuildTrials()
        {
            _trialIndex = 0;
            var nav = _stage.Navigation;
            var prof = ProfileFor(_template);
            _profile = prof;
            var lip = ((double)_lip.X, (double)_lip.Y, (double)_lip.Z);
            // Largest straight run-up that stays inside the navigation bounds.
            var backLimit = 30000.0;
            if (_dirX > 0.01)
                backLimit = Math.Min(backLimit, (lip.Item1 - (double)nav.MinX - 300) / _dirX);
            else if (_dirX < -0.01)
                backLimit = Math.Min(backLimit, ((double)nav.MaxX - 300 - lip.Item1) / -_dirX);
            if (_dirZ > 0.01)
                backLimit = Math.Min(backLimit, (lip.Item3 - (double)nav.MinZ - 300) / _dirZ);
            else if (_dirZ < -0.01)
                backLimit = Math.Min(backLimit, ((double)nav.MaxZ - 300 - lip.Item3) / -_dirZ);
            var accelDistTop = prof.DispPerStat * _top * _top / (2 * Math.Max(prof.AccelStatPerTick, 0.001));
            var straightLen = Math.Min(backLimit, Math.Clamp(accelDistTop, 2500, 30000));

            // Straight approaches at several run-up lengths.
            foreach (var frac in new[] { 1.0, 0.8, 0.6, 0.45, 0.3, 1.6, 1.3 })
            {
                var len = Math.Max(1200, Math.Min(backLimit, straightLen * frac));
                var sx = lip.Item1 - _dirX * len;
                var sz = lip.Item3 - _dirZ * len;

                if (!SupportAt(sx, sz, lip.Item2, out var sy) && !SupportAt(sx, sz, (double)World.Ground, out sy))
                    continue;
                var trial = new Trial { TanX = _dirX, TanZ = _dirZ, Speed = _top, Name = $"straight{frac}" };
                var lipY = SupportAt(lip.Item1, lip.Item3, sy, out var ly) ? ly : lip.Item2;
                var nStraight = Math.Max(2, (int)Math.Ceiling(len / 100));

                for (var i = 0; i <= nStraight; i++)
                {
                    var t = i / (double)nStraight;
                    trial.Pts.Add((sx + (lip.Item1 - sx) * t, sy + (lipY - sy) * t, sz + (lip.Item3 - sz) * t));
                    trial.Want.Add(_top);
                }

                _trials.Add(trial);
            }

            // Rolling arc approaches are speculative: the straight in-bounds sweep already
            // validates the reachable band, and high-energy arc trials overfly the elevated
            // deck in the ShortLanding negative control. Re-enable only with a lead-aligned
            // live follower and the full-approach scenarios from the navigation plan.
            const bool RollingArcTrials = false;

            if (RollingArcTrials && prof.DispPerStat > 0.001 && prof.AccelStatPerTick > 0.001 && prof.LatAccelDisp > 0.01)
            {
                var leftFX = -_dirZ;
                var leftFZ = _dirX;

                foreach (var side in new[] { 1.0, -1.0 })
                {
                    foreach (var phiDeg in new[] { 90.0, 110.0, 130.0 })
                    {
                        foreach (var frac in new[] { 0.75, 0.85, 0.9, 0.95 })
                        {
                            var phi = phiDeg * Math.PI / 180;
                            var ve = _top * frac;
                            var r = ve * prof.DispPerStat * (ve * prof.DispPerStat) / prof.LatAccelDisp;

                            if (r < 600)
                                continue;
                            if (r * Math.Sin(phi) > backLimit - 100)
                                continue;
                            var sgn = side * phi;
                            var hx = _dirX * Math.Cos(sgn) + _dirZ * Math.Sin(sgn);
                            var hz = -_dirX * Math.Sin(sgn) + _dirZ * Math.Cos(sgn);
                            var leftHX = -hz;
                            var leftHZ = hx;
                            var sx = lip.Item1 + side * (leftFX - leftHX) * r;
                            var sz = lip.Item3 + side * (leftFZ - leftHZ) * r;
                            var cx = sx + side * leftHX * r;
                            var cz = sz + side * leftHZ * r;

                            if (!InBounds(sx, sz, 300) || !InBounds(lip.Item1, lip.Item3, 100))
                                continue;
                            var leadLen = 3000.0;
                            var lax = sx - hx * leadLen;
                            var laz = sz - hz * leadLen;

                            if (!InBounds(lax, laz, 300))
                            {
                                leadLen = 1000;
                                lax = sx - hx * leadLen;
                                laz = sz - hz * leadLen;

                                if (!InBounds(lax, laz, 300))
                                    continue;
                            }

                            double ay;

                            if (!SupportAt(lax, laz, (double)World.Ground, out ay))
                                continue;
                            double sy2;

                            if (!SupportAt(sx, sz, ay, out sy2) || Math.Abs(sy2 - ay) > 700)
                                continue;
                            var trial = new Trial
                            {
                                TanX = hx, TanZ = hz, Speed = _top, Name = $"arc{side} p{phiDeg} f{frac} r{r:0}"
                            };
                            var lipY = lip.Item2;
                            var nLead = Math.Max(3, (int)Math.Ceiling(leadLen / 100));

                            for (var i = 0; i < nLead; i++)
                            {
                                var t = i / (double)nLead;
                                trial.Pts.Add((lax + (sx - lax) * t, ay + (sy2 - ay) * t, laz + (sz - laz) * t));
                                trial.Want.Add(ve);
                            }

                            var nArc = Math.Max(8, (int)Math.Ceiling(r * phi / 100));
                            var ux = sx - cx;
                            var uz = sz - cz;

                            for (var i = 0; i <= nArc; i++)
                            {
                                var th = i / (double)nArc * phi;
                                var cosT = Math.Cos(th);
                                var sinT = Math.Sin(th);
                                var px = cx + ux * cosT + hx * r * sinT;
                                var pz = cz + uz * cosT + hz * r * sinT;
                                var t = th / phi;
                                var py = sy2 + (lipY - sy2) * t * t;
                                trial.Pts.Add((px, py, pz));
                                trial.Want.Add(ve);
                            }

                            _trials.Add(trial);
                        }
                    }
                }
            }

            Trace.Add($"trials={_trials.Count} backLimit={backLimit:0} straightLen={straightLen:0}");

            if (_trials.Count == 0)
            {
                Result.Success = false;
                Done = true;
            }
        }

        private bool StartTrial()
        {
            if (_trialIndex < 0 || _trialIndex >= _trials.Count)
                return false;
            var trial = _trials[_trialIndex];

            if (trial.Pts.Count < 2)
                return false;
            Trace
                .Add(
                    $"start {trial.Name} lead={(double)trial.Pts[0].X:0},{(double)trial.Pts[0].Z:0} tan={trial.TanX:0.00},{trial.TanZ:0.00} n={trial.Pts.Count}"
                );
            var s = trial.Pts[0];
            var car = new BackendCar(_template.Rad, 99, 0, 0, false);
            car.CarPhysics.Power = (fix64)_probePower;
            car.DamagesStageObjects = false;
            car.Position = new f64Vector3((fix64)s.X, (fix64)(s.Y - (double)car.GroundAt), (fix64)s.Z);
            var yawDeg = Math.Atan2(-trial.TanX, trial.TanZ) * 180 / Math.PI;
            car.Rotation = new f64Euler(
                f64AngleSingle.FromDegrees((fix64)yawDeg),
                f64AngleSingle.ZeroAngle,
                f64AngleSingle.ZeroAngle
            );
            car.CarPhysics.SeedStartPose(car.Rotation);
            _car = car;
            _tick = 0;
            _wasGrounded = true;
            _airTicks = 0;
            _landedTicks = 0;
            _ticksSinceAir = 0;
            _wrongTicks = 0;
            _touchdownChecked = false;
            _gateCrossed = false;
            _tookOff = false;
            _takeoffOwner = -99;
            _groundTrack.Clear();
            Result.FirstTouchdownOwner = -1;
            _crestSpeed = -1;
            _takeoffCrest = -1;
            _idx = 0;
            _prevX = car.Position.X;
            _prevZ = car.Position.Z;
            _arc = [];

            return true;
        }

        private void TickTrial()
        {
            var car = _car!;
            var trial = _trials[_trialIndex];
            var mad = car.CarPhysics;
            var nav = _stage.Navigation;
            FrameTrace.ClearMessages();
            var sp = Math.Abs((double)mad.Speed);
            var profL = _profile ?? ProfileFor(car);
            var look = Math.Clamp(sp * profL.DispPerStat * 25.0, (double)car.MaxRadius * 2.0, (double)car.MaxRadius * 8.0);

            // Advance progress to the nearest point ahead.
            while (_idx < trial.Pts.Count - 1)
            {
                var d0 = Math.Sqrt(
                    Math.Pow((double)car.Position.X - trial.Pts[_idx].X, 2)
                    + Math.Pow(
                        (double)car.Position.Z - trial.Pts[_idx].Z,
                        2
                    )
                );
                var d1 = Math.Sqrt(
                    Math.Pow((double)car.Position.X - trial.Pts[_idx + 1].X, 2)
                    + Math.Pow(
                        (double)car.Position.Z - trial.Pts[_idx + 1].Z,
                        2
                    )
                );

                if (d1 < d0 || d0 < 120)
                    _idx++;
                else
                    break;
            }

            var tgtIdx = _idx;
            var dCur = Math.Sqrt(
                Math.Pow((double)car.Position.X - trial.Pts[_idx].X, 2)
                + Math.Pow(
                    (double)car.Position.Z - trial.Pts[_idx].Z,
                    2
                )
            );
            var rem = Math.Max(0, look - dCur);
            var acc = 0.0;

            while (tgtIdx < trial.Pts.Count - 1 && acc < rem)
            {
                acc += Math.Sqrt(
                    Math.Pow(trial.Pts[tgtIdx + 1].X - trial.Pts[tgtIdx].X, 2)
                    + Math.Pow(
                        trial.Pts[tgtIdx + 1].Z - trial.Pts[tgtIdx].Z,
                        2
                    )
                );
                tgtIdx++;
            }

            var alongNow = (double)(car.Position.X - _lip.X) * _dirX + (double)(car.Position.Z - _lip.Z) * _dirZ;
            var groundedNow = mad.Mtouch || mad.Wtouch || mad.OnGroundPlane;
            double tgtX = trial.Pts[Math.Min(tgtIdx, trial.Pts.Count - 1)].X;
            double tgtZ = trial.Pts[Math.Min(tgtIdx, trial.Pts.Count - 1)].Z;
            var want = trial.Want[Math.Min(_idx + 1, trial.Want.Count - 1)];
            var flying = !groundedNow && _tick > 2;

            // With an air gate still ahead the flight aims through it rather than at the deck.
            var gateAhead = _airGate is not null && !_gateCrossed;

            if (flying && trial.Boost)
            {
                tgtX = (double)(gateAhead ? _airGate!.Position.X : _landing.Point.X);
                tgtZ = (double)(gateAhead ? _airGate!.Position.Z : _landing.Point.Z);
                want = _top;
            }
            else if (flying || alongNow > -150)
            {
                tgtX = (double)_lip.X + _dirX * (alongNow + 5000);
                tgtZ = (double)_lip.Z + _dirZ * (alongNow + 5000);
                want = _top;
            }

            if (trial.Cap > 0)
                want = Math.Min(want, trial.Cap);
            var ctl = TrackSample(car, (fix64)tgtX, (fix64)tgtZ, want, flying, profL);
            var up = ctl.Up;
            var down = ctl.Down;
            var left = ctl.Left;
            var right = ctl.Right;
            var handb = false;

            if (flying && trial.Boost)
            {
                if (trial.AltitudeHold)
                {
                    if (_gateCrossed || _touchdownChecked)
                    {
                        up = false;
                        down = false;
                        left = false;
                        right = false;
                        handb = false;
                    }
                    else
                    {
                        var altOn = (double)car.Position.Y + (double)mad.SummedWheelVelocity.Y * 0.1 > trial.Altitude;
                        var entering = mad.StuntState != 2;
                        up = entering || altOn;
                        down = entering || altOn;
                        left = false;
                        right = false;
                        handb = entering;
                    }
                }
                else
                {
                    var aimDeg = Math.Atan2(tgtZ - (double)car.Position.Z, tgtX - (double)car.Position.X)
                                 * 180
                                 / Math.PI
                                 - 90;
                    var offB = aimDeg - NavigationDriver.HeadingDeg(car);
                    while (offB <= -180)
                        offB += 360;
                    while (offB > 180)
                        offB -= 360;
                    if (offB > 3)
                        car.CarPhysics.TurnYaw((fix64)(-3));
                    else if (offB < -3)
                        car.CarPhysics.TurnYaw((fix64)3);
                    var supportY = (double)car.Position.Y + (double)car.GroundAt;
                    var needHeight = !_touchdownChecked
                                     && (gateAhead
                                         || trial.SustainBoost
                                         || supportY
                                         > (double)_landing.Point.Y
                                         + 25);
                    up = needHeight;
                    down = needHeight;
                    left = false;
                    right = false;
                    handb = needHeight && mad.StuntState != 2;
                }
            }

            car.Control.Up = up;
            car.Control.Down = down;
            car.Control.Left = left;
            car.Control.Right = right;
            car.Control.Handb = handb;
            car.Drive(_stage);

            var pendingGate = _airGate ?? _rollGate;

            if (pendingGate is not null && !_gateCrossed)
            {
                var v = new f64Vector3(
                    mad.Scx[0] + mad.Scx[1] + mad.Scx[2] + mad.Scx[3],
                    mad.Scy[0] + mad.Scy[1] + mad.Scy[2] + mad.Scy[3],
                    mad.Scz[0] + mad.Scz[1] + mad.Scz[2] + mad.Scz[3]
                )
                        / 4;
                _gateCrossed = Helpers.CheckPointHelper.CheckpointBox(pendingGate, v).ResolveCollision(car.Position) is not null;
            }

            if (trial.AltitudeHold && _gateCrossed && _touchdownChecked)
            {
                SucceedTrial(trial);

                return;
            }

            var moved = Math.Abs((double)(car.Position.X - _prevX)) + Math.Abs((double)(car.Position.Z - _prevZ));
            _prevX = car.Position.X;
            _prevZ = car.Position.Z;

            if (moved > 6000 || car.Wasted)
            {
                NextTrial();

                return;
            }

            if (_tick % 10 == 0)
                _arc.Add(((float)car.Position.X, (float)(car.Position.Y + car.GroundAt), (float)car.Position.Z));
            var grounded = mad.Mtouch || mad.Wtouch || mad.OnGroundPlane;
            var alongT = (double)(car.Position.X - _lip.X) * _dirX + (double)(car.Position.Z - _lip.Z) * _dirZ;
            if (grounded && alongT > -1000 && alongT < 150)
                _crestSpeed = (double)mad.Speed;
            if (grounded && !_tookOff)
                _groundTrack.Add(car.Position);

            if (!grounded && _wasGrounded)
            {
                if (!_tookOff)
                {
                    _tookOff = true;
                    _takeoffOwner = LastGroundOwner(car.GroundAt);
                }

                if (_airTicks == 0)
                {
                    _airTicks = 1;
                    _takeoffCrest = (double)mad.Speed;
                    Trace
                        .Add(
                            $"{trial.Name} tko t{_tick} pos={(double)car.Position.X:0},{(double)car.Position.Y:0},{(double)car.Position.Z:0} sp={(double)mad.Speed:0} idx{_idx} lipOwner={_landing.OwnerIndex} groundOwner={_takeoffOwner}"
                        );
                }

                if (alongT > -1000)
                    _crestSpeed = (double)mad.Speed;
            }
            else if (!grounded)
            {
                _airTicks++;
                _landedTicks = 0;
            }
            else if (_airTicks > 5)
            {
                var surfaceGrounded = grounded;
                var pastLip = alongT > 0;
                var landingSpan = Math.Max(
                    1200,
                    Math.Sqrt((double)_landing.DX * (double)_landing.DX + (double)_landing.DZ * (double)_landing.DZ) * 0.35
                );
                var beyondLanding = (double)(car.Position.X - _landing.Point.X) * _dirX
                                    + (double)(car.Position.Z
                                               - _landing.Point
                                        .Z)
                                    * _dirZ
                                    > landingSpan;
                var nearLandingPoint = Math.Sqrt(
                    Math.Pow((double)(car.Position.X - _landing.Point.X), 2)
                    + Math.Pow(
                        (double)(car.Position.Z - _landing.Point.Z),
                        2
                    )
                )
                                       < 3500;

                if (pastLip && surfaceGrounded)
                {
                    _ticksSinceAir++;
                    var sy = car.Position.Y + car.GroundAt;
                    NavSupport ls = default;
                    var hasSup = nav.TryGetSupportNear(car.Position.X, car.Position.Z, sy, out ls);
                    var ownerOk = hasSup
                                  && !ls.Blocked
                                  && ls.OwnerIndex >= 0
                                  && (ls.OwnerIndex == _landing.LandingOwnerIndex
                                      || fix64.Abs(ls.Y - _landing.Point.Y)
                                      <= (fix64)50);
                    var supported = hasSup && ls.OwnerIndex >= 0;

                    if (ownerOk || mad.Mtouch || mad.OnGroundPlane || supported)
                    {
                        if (!_touchdownChecked)
                        {
                            _touchdownChecked = true;
                            Result.FirstTouchdownOwner = hasSup ? ls.OwnerIndex : -1;
                            if (hasSup && ls.OwnerIndex >= 0 && ls.OwnerIndex != _landing.LandingOwnerIndex)
                                Result.WrongOwnerTouchdown = ls.OwnerIndex;
                            var touchAlong = (double)(car.Position.X - _landing.Point.X) * _dirX
                                             + (double)(car.Position.Z
                                                        - _landing.Point.Z)
                                             * _dirZ;
                            Trace
                                .Add(
                                    $"TOUCH t{_tick} pos={(double)car.Position.X:0},{(double)car.Position.Y:0},{(double)car.Position.Z:0} sup={ls.OwnerIndex}@{ls.Y:0} want={_landing.LandingOwnerIndex} land=({(double)_landing.Point.X:0},{(double)_landing.Point.Y:0},{(double)_landing.Point.Z:0}) near={nearLandingPoint} has={hasSup} along={touchAlong:0} span={landingSpan:0} ok={ownerOk}"
                                );

                            if (!ownerOk)
                            {
                                NextTrial();

                                return;
                            }
                        }

                        if (ownerOk)
                        {
                            _landedTicks++;
                            _wrongTicks = 0;
                        }
                        else if (hasSup && !ls.Blocked)
                        {
                            NextTrial();

                            return;
                        }
                        else
                        {
                            _landedTicks = 0;
                            _wrongTicks++;

                            if (_wrongTicks >= 12)
                            {
                                NextTrial();

                                return;
                            }
                        }
                    }
                    else
                    {
                        _landedTicks = 0;
                        _wrongTicks = 0;
                    }
                }
                else
                {
                    _landedTicks = 0;
                    _wrongTicks = 0;
                }

                if (_landedTicks >= 12)
                {
                    if (_rollGate is not null && !_gateCrossed)
                    {
                        var gateAlong = (double)(_rollGate.Position.X - _lip.X) * _dirX
                                        + (double)(_rollGate.Position.Z - _lip.Z) * _dirZ;

                        if (alongT > gateAlong + 800)
                        {
                            NextTrial();

                            return;
                        }
                    }
                    else
                    {
                        SucceedTrial(trial);

                        return;
                    }
                }

                if (beyondLanding && !_touchdownChecked || _wrongTicks >= 12 || _ticksSinceAir > 150)
                {
                    NextTrial();

                    return;
                }
            }

            _wasGrounded = grounded;
            _tick++;
            if (_tick >= 300 + (int)(trial.Pts.Count * 4))
                NextTrial();
        }

        // The surface under the last grounded tick that had an open one.
        private int LastGroundOwner(fix64 groundAt)
        {
            for (var i = _groundTrack.Count - 1; i >= 0; i--)
            {
                var at = _groundTrack[i];

                if (_stage.Navigation.TryGetSupportNear(at.X, at.Z, at.Y + groundAt, out var support))
                    return support.OwnerIndex;
            }

            return -99;
        }

        private void SucceedTrial(Trial trial)
        {
            if ((_airGate ?? _rollGate) is not null && !_gateCrossed)
            {
                Trace.Add($"REJECT {trial.Name} landed without passing the air gate crest={_crestSpeed:0}");
                NextTrial();

                return;
            }

            if (!_tookOff || _takeoffOwner != _landing.OwnerIndex || _crestSpeed < 0)
            {
                Trace
                    .Add(
                        $"REJECT {trial.Name} noLaunchDeparture tookOff={_tookOff} takeoffOwner={_takeoffOwner} lipOwner={_landing.OwnerIndex} crest={_crestSpeed:0}"
                    );
                NextTrial();

                return;
            }

            var crest = trial.AltitudeHold ? _takeoffCrest : _crestSpeed;
            Trace
                .Add(
                    $"SUCCEED {trial.Name} landOwner={_landing.LandingOwnerIndex} pos={(double)_car!.Position.X:0},{(double)_car.Position.Y:0},{(double)_car.Position.Z:0} crest={crest:0}"
                );

            if (trial.Sweep)
            {
                // A slower entry still landed: widen the validated window downwards and try a slower one.
                Result.Lo = Math.Min(Result.Lo, crest * 0.97);
                Trace.Add($"SWEEP ok cap={trial.Cap:0} crest={crest:0} lo={Result.Lo:0}");
                NextSweep();

                return;
            }

            Result.Success = true;
            Result.Lo = crest * 0.97;
            Result.Hi = crest * 1.03;
            Result.Stunt = false;
            Result.Boost = trial.Boost;
            Result.SustainBoost = trial.SustainBoost;
            Result.Altitude = trial.Altitude;
            Result.Arc = _arc;
            Result.HasApproach = true;
            Result.LeadX = (float)trial.Pts[0].X;
            Result.LeadY = (float)trial.Pts[0].Y;
            Result.LeadZ = (float)trial.Pts[0].Z;
            Result.LeadTanX = trial.TanX;
            Result.LeadTanZ = trial.TanZ;
            Result.ArcSpeed = (float)trial.Speed;
            Result.Path = [];
            Result.PathSpeed = [];

            for (var i = 0; i < trial.Pts.Count; i++)
            {
                Result.Path.Add(((float)trial.Pts[i].X, (float)trial.Pts[i].Y, (float)trial.Pts[i].Z));
                Result.PathSpeed.Add((float)trial.Want[Math.Min(i, trial.Want.Count - 1)]);
            }

            if (!trial.Boost && !_sweepQueued && EntrySweep)
            {
                _sweepQueued = true;
                _sweepSource = trial;
                foreach (var frac in new[] { 0.9, 0.8, 0.7 })
                    _sweepCaps.Enqueue(crest * frac);
                NextSweep();

                return;
            }

            Done = true;
        }

        private void NextSweep()
        {
            _car = null;
            _arc = [];

            if (_sweepSource is null || _sweepCaps.Count == 0)
            {
                Done = true;

                return;
            }

            var src = _sweepSource;
            _trials.Add(new Trial
            {
                TanX = src.TanX, TanZ = src.TanZ, Speed = src.Speed, Name = src.Name + "sweep",
                Pts = src.Pts, Want = src.Want, Cap = _sweepCaps.Dequeue(), Sweep = true
            });
            _trialIndex = _trials.Count - 1;
        }
    }

    /// <summary>Probe slower entries after the first success to widen the validated window downwards.</summary>
    internal static bool EntrySweep = true;

    private readonly record struct ProfileKeyData(
        string FileName,
        fix64 Swits2,
        fix64 AcelfX,
        fix64 Grip,
        fix64 Maxmag
    );

    private static readonly Dictionary<ProfileKeyData, NavProfile> ProfileCache = new();

    private static ProfileKeyData ProfileKey(BackendCar template)
        => new(
            template.Rad.FileName,
            template.Stats.Swits[2],
            template.Stats.Acelf.X,
            template.Stats.Grip,
            template.Stats.Maxmag
        );

    public static double AvailableTopSpeed(BackendCar car)
    {
        var sw = Math.Abs((double)car.Stats.Swits[2]);
        if (sw <= 0)
            sw = 2500;
        var power = Math.Max((double)car.CarPhysics.Power, 40.0);

        return sw * (0.5 + power / 196.0);
    }

    public static bool IsMeasured(BackendCar template) => ProfileCache.ContainsKey(ProfileKey(template));

    public static NavProfile ProfileFor(BackendCar template)
    {
        var key = ProfileKey(template);

        if (ProfileCache.TryGetValue(key, out var cached))
            return cached;
        var profile = Measure(template);
        ProfileCache[key] = profile;

        return profile;
    }

    private static BackendStage FlatStage()
    {
        return new BackendStage(
            "navprobe-flat",
            StageLoader.FromLines(
                "navprobe-flat",
                [
                    "maxl(3,-200000,0)", "maxr(3,200000,0)", "maxb(3,-200000,0)", "maxt(3,200000,0)"
                ]
            )
        );
    }

    private static BackendCar ProbeCar(BackendCar template, BackendStage stage)
    {
        var car = new BackendCar(template.Rad, 98, 0, 0, false);
        car.DamagesStageObjects = false;
        car.Position = new f64Vector3(0, World.Ground - car.GroundAt, 0);

        return car;
    }

    private static NavProfile Measure(BackendCar template)
    {
        var stage = FlatStage();
        var top = Math.Abs((double)template.Stats.Swits[2]);
        if (top <= 0)
            top = 2500;
        var profile = new NavProfile { TopSpeedStat = top };
        {
            var car = ProbeCar(template, stage);
            var mad = car.CarPhysics;
            var speed100 = 0.0;
            var x100 = 0.0;
            var z100 = 0.0;

            for (var t = 0; t < 120; t++)
            {
                FrameTrace.ClearMessages();
                car.Control.Up = true;
                car.Control.Down = false;
                car.Control.Left = false;
                car.Control.Right = false;
                car.Control.Handb = false;
                car.Drive(stage);

                if (t == 59)
                {
                    speed100 = (double)mad.Speed;
                    x100 = (double)car.Position.X;
                    z100 = (double)car.Position.Z;
                }
            }

            var speed200 = (double)mad.Speed;
            var dx = (double)car.Position.X - x100;
            var dz = (double)car.Position.Z - z100;
            var disp = Math.Sqrt(dx * dx + dz * dz);
            var avgSpeed = (speed100 + speed200) / 2;
            profile.AccelStatPerTick = Math.Max((speed200 - speed100) / 60.0, 0.001);
            profile.DispPerStat = avgSpeed > 1 ? disp / 60.0 / avgSpeed : 0.035;
            if (profile.DispPerStat <= 0)
                profile.DispPerStat = 0.035;
        }
        {
            var car = ProbeCar(template, stage);
            var mad = car.CarPhysics;
            mad.Speed = (fix64)top;
            for (var w = 0; w < 4; w++)
                mad.Scz[w] = (fix64)top;
            var x0 = (double)car.Position.X;
            var z0 = (double)car.Position.Z;
            var stopTicks = 120;

            for (var t = 0; t < 120; t++)
            {
                FrameTrace.ClearMessages();
                car.Control.Down = true;
                car.Control.Up = false;
                car.Drive(stage);

                if (Math.Abs((double)mad.Speed) < 1)
                {
                    stopTicks = t + 1;

                    break;
                }
            }

            var dx = (double)car.Position.X - x0;
            var dz = (double)car.Position.Z - z0;
            profile.StopDistanceFromTop = Math.Sqrt(dx * dx + dz * dz);
            profile.BrakeDecelStatPerTick = Math.Max(top / Math.Max(stopTicks, 1), 0.001);
        }
        var latMin = double.MaxValue;

        foreach (var frac in new[] { 0.5, 0.7, 0.85 })
        {
            var car = ProbeCar(template, stage);
            var mad = car.CarPhysics;
            var v = top * frac;
            mad.Speed = (fix64)v;
            for (var w = 0; w < 4; w++)
                mad.Scz[w] = (fix64)v;
            var px = (double)car.Position.X;
            var pz = (double)car.Position.Z;
            var dist = 0.0;
            var pathTurn = 0.0;
            var prevAng = 0.0;
            var haveAng = false;

            for (var t = 0; t < 50; t++)
            {
                FrameTrace.ClearMessages();
                car.Control.Up = true;
                car.Control.Left = true;
                car.Control.Right = false;
                car.Control.Down = false;
                car.Control.Handb = false;
                car.Drive(stage);
                var x = (double)car.Position.X;
                var z = (double)car.Position.Z;
                var ddx = x - px;
                var ddz = z - pz;
                var step = Math.Sqrt(ddx * ddx + ddz * ddz);

                if (step > 0.01)
                {
                    var ang = Math.Atan2(ddz, ddx);

                    if (haveAng)
                    {
                        var da = ang - prevAng;
                        while (da > Math.PI)
                            da -= 2 * Math.PI;
                        while (da < -Math.PI)
                            da += 2 * Math.PI;
                        pathTurn += Math.Abs(da);
                    }

                    prevAng = ang;
                    haveAng = true;
                    dist += step;
                }

                px = x;
                pz = z;
            }

            var radius = pathTurn > 0.01 ? dist / pathTurn : 4000;
            var disp = v * profile.DispPerStat;
            var lat = disp * disp / Math.Max(radius, 1);
            if (lat > 0.05 && lat < latMin)
                latMin = lat;
            if (frac == 0.5)
                profile.TurnRadiusQuarter = radius;
        }

        profile.LatAccelDisp = latMin == double.MaxValue ? 1.0 : latMin;

        return profile;
    }
}

internal sealed class NavProfile
{
    public double TopSpeedStat;
    public double AccelStatPerTick;
    public double BrakeDecelStatPerTick;
    public double DispPerStat = 0.035;
    public double StopDistanceFromTop;
    public double LatAccelDisp;
    public double TurnRadiusQuarter = 4000;
}
