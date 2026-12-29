using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FixedMathSharp;
using FixedMathSharp.Random;
using Maxine.Extensions.Collections;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Collision;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Hud;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;

/*************************************
 *
 *************************************
 *
 * IF YOU CHANGE ANYTHING HERE RELATING TO PHYSICS, MAKE SURE TO UPDATE THE VERSION NUMBER OF SAVED DEMOS
 * AS ALL DEMOS WILL DESYNC IF THE COLLISIONS OR PHYSICS ARE UPDATED.
 *
 *************************************
 *
 **************************************/

namespace NFMWorldLibrary;

// public struct CollisionSubstep
// {
//     public InlineArray4<fix64> wheelx;
//     public InlineArray4<fix64> wheely;
//     public InlineArray4<fix64> wheelz;
// }

[PluginVisible]
public enum SurfaceType
{
    Road = 0,
    OffTrack = 1,
    OffRoad = 2,
    Bump = 3,
    BumpySides = 4,
    Spikes = 5
}

[PluginVisible]
public partial class CarPhysics
{
    private readonly Dictionary<int, StageImpact> _stageImpacts = [];
    private readonly Dictionary<int, int> _lastStageImpact = [];
    private int _stageCollisionTick;
    private int _deathZoneTick;
    private int _waterSubmergedTicks;
    private int _waterDamage;
    private int _waterEntryDamage;
    private int _waterHealAccumulator;

    private int _rampGripTicks;
    private static readonly fix64 _tickRate = Physics.PHYSICS_MULTIPLIER_F64;
    private static readonly fix64 _oneOverTickRate = 1 / _tickRate;

    [PluginVisible] public bool Halted = false;

    [PluginVisible] public bool BackwardsTabletop;

    [PluginVisible] public int CapsizedCounter;

    [PluginVisible] public bool BadLanding;

    [PluginVisible] public readonly UnlimitedArray<bool> _caught = [];

    [PluginVisible] public CarStats Stat;

    /// <summary>Set once the car is attached to a stage; used to pick its recharged stat set.</summary>
    public BackendCar? Car;

    [PluginVisible] public int Cn;

    [PluginVisible] public int Cntdest;

    [PluginVisible] public int _cntouch;

    /// <summary>
    /// Is colliding with the client player car
    /// </summary>
    [PluginVisible] public bool _collidingWithClientPlayer;

    [PluginVisible] public readonly Array2D<int> _crank = new(4, 4);

    [PluginVisible] public readonly Array2D<int> _lcrank = new(4, 4);

    [PluginVisible] public fix64 Cxz;

    [PluginVisible] public fix64 StaticCameraXz;

    [PluginVisible] public int _dcnt;

    [PluginVisible] public fix64 DownComponent;

    [PluginVisible] public fix64 LeftComponent;

    [PluginVisible] public bool Wasted;

    /// <summary>True when the current wasted state came from staying submerged past the stage grace period.</summary>
    [PluginVisible] public bool Drowned;

    public float WaterDamageFraction => Stat.Maxmag > 0
        ? Math.Clamp((float)_waterDamage / Stat.Maxmag, 0f, 1f)
        : 0f;

    [PluginVisible] public readonly UnlimitedArray<bool> _dominate = [];

    [PluginVisible] public readonly fix64 _drag = fix64.Half;

    [PluginVisible] public int _fixes = -1;

    [PluginVisible] public fix64 _forca;

    [PluginVisible] public bool ForwardTabletop;

    [PluginVisible] public fix64 _turnXz;

    [PluginVisible] public bool Gtouch;

    /// <summary>Any wheel touched the world ground plane this tick (as opposed to a track piece).</summary>
    [PluginVisible] public bool OnGroundPlane;

    private MaskedInt _damagePoints;

    [PluginVisible]
    public int DamagePoints
    {
        get => _damagePoints;
        set => _damagePoints = value;
    }

    [PluginVisible] public int Im;

    [PluginVisible] public int Lastcolido;

    /// <summary>
    /// Car responsible for the current crash chain, or -1 when no car is responsible.
    /// </summary>
    [PluginVisible] public int LastDamageFrom = -1;

    internal PlayerDepartureReason? DepartureReason { get; private set; }

    internal void MarkDeparted(PlayerDepartureReason reason)
    {
        DepartureReason ??= reason;
        Wasted = true;
        DamagePoints = Math.Max(DamagePoints, Stat.Maxmag);
        Cntdest = 7;
        Halted = true;
        Newcar = false;
        ResetDamageCredit();
    }

    private bool _hasDamageCredit;
    private int _damageCreditAge;
    private int _damageCreditRecovery;
    private int _damageAtCreditTick;
    internal const int DamageCreditRecoveryTicks = (int)(2 * Physics.TargetTps);
    internal const int DamageCreditTimeoutTicks = (int)(10 * Physics.TargetTps);

    internal void RecordDamageSource(int sourceCar)
    {
        if (_replayingPrediction || Wasted || Cntdest > 0)
            return;
        sourceCar = _crashContact?.OtherCar ?? sourceCar;

        if (sourceCar < 0 || sourceCar == Im)
            return;
        LastDamageFrom = sourceCar;
        _hasDamageCredit = true;
        _damageCreditAge = 0;
        _damageCreditRecovery = 0;
        _damageAtCreditTick = DamagePoints;
    }

    internal void UpdateDamageCredit()
    {
        if (!_hasDamageCredit || Wasted || Cntdest > 0 || DamagePoints >= Stat.Maxmag)
            return;

        if (++_damageCreditAge >= DamageCreditTimeoutTicks)
        {
            ResetDamageCredit();

            return;
        }

        var pitch = fix64.Abs(Pxy % 360);
        var roll = fix64.Abs(Pzy % 360);
        var recovered = Mtouch
                        && Skid == 0
                        && !BadLanding
                        && CapsizedCounter == 0
                        && (pitch < 45 || pitch > 315)
                        && (roll < 45 || roll > 315)
                        && DamagePoints == _damageAtCreditTick;
        _damageAtCreditTick = DamagePoints;
        _damageCreditRecovery = recovered ? _damageCreditRecovery + 1 : 0;
        if (_damageCreditRecovery >= DamageCreditRecoveryTicks)
            ResetDamageCredit();
    }

    internal void ResetDamageCredit()
    {
        LastDamageFrom = -1;
        _hasDamageCredit = false;
        _damageCreditAge = 0;
        _damageCreditRecovery = 0;
        _damageAtCreditTick = DamagePoints;
    }

    [PluginVisible] public sbyte StuntState;

    [PluginVisible] public fix64 _lxz;

    [PluginVisible] public bool Mtouch;

    [PluginVisible] public fix64 Mxz;

    [PluginVisible] public int _numRoofDamage;

    [PluginVisible] public bool Newcar;

    [PluginVisible] public int Newedcar;

    [PluginVisible] public int _nmlt = 1;

    [PluginVisible] public bool Nofocus;

    [PluginVisible] public int Outshakedam = 0;

    [PluginVisible] public bool PressDown;

    [PluginVisible] public bool PressLeft;

    [PluginVisible] public int _pmlt = 1;

    [PluginVisible] public int Point;

    private MaskedFixed _power = (fix64)98;

    [PluginVisible]
    public fix64 Power
    {
        get => _power;
        set => _power = value;
    }

    [PluginVisible] public fix64 Powerup;

    [PluginVisible] public bool PressRight;

    [PluginVisible] public bool PressUp;

    [PluginVisible] public bool Pushed;

    [PluginVisible] public fix64 Pxy;

    // DEBUG: orientation jump detector, remove once the mid-air flip is found
    private fix64 _dbgPxy, _dbgPzy, _dbgXz;

    [PluginVisible] public fix64 Pzy;

    [PluginVisible] public fix64 RightComponent;

    [PluginVisible] public bool RightTabletop;

    [PluginVisible] public SafeInlineArray4<fix64> Scx;

    [PluginVisible] public SafeInlineArray4<fix64> Scy;

    [PluginVisible] public SafeInlineArray4<fix64> Scz;

    [PluginVisible] public int Shakedam;

    [PluginVisible] public sbyte Skid;

    private MaskedFixed _speed;

    [PluginVisible]
    public fix64 Speed
    {
        get => _speed;
        set => _speed = value;
    }

    [PluginVisible] public int RoofDamage;

    [PluginVisible] public int _surfCount;

    [PluginVisible] public bool Surfing;

    [PluginVisible] public fix64 _tilt;

    [PluginVisible] public fix64 TotalStuntXy;

    [PluginVisible] public fix64 TotalStuntXz;

    [PluginVisible] public fix64 TotalStuntZy;

    private fix64 _tabletopXyOrigin;
    private fix64 _tabletopZyOrigin;

    [PluginVisible] public int TabletopCounter;
    internal CompletedStunt LatestStunt;
    internal bool UsesRemoteStuntFeedback;

    [PluginVisible] public fix64 Txz;

    [PluginVisible] public fix64 UpComponent;

    [PluginVisible] public bool Wtouch;

    [PluginVisible] public int _xtpower;

    [PluginVisible] internal bool IsClientPlayer;

    [PluginVisible] internal int Mtcount = 0;

    [PluginVisible] internal fix64 py = 0;

    private const int DamageSampleGroups = 27;
    private const int DamageSamplesPerGroup = 4;
    internal const int DamageSamplesPerImpact = DamageSampleGroups * DamageSamplesPerGroup;

    private CrashContactContext? _crashContact;
    private bool _replayingPrediction;
    internal uint RepairRevision { get; private set; }

    // Stats with the stage's physics overrides and the current damage applied, refreshed once
    // per tick. Cleared when the stage changes.
    private EffectiveStats _effective;
    private bool _hasEffective;
    private BackendStage? _effectiveStage;

    /// <summary>
    /// Whether any wheel had ground contact as of the end of the last <see cref="Drive"/>.
    /// Gamemodes read this to decide when a car can be launched or pushed.
    /// </summary>
    [PluginVisible]
    public bool Grounded { get; private set; }

    /// <summary>
    /// Adds a world-space impulse to all four wheels' velocities. Y is positive downward, so a
    /// positive <paramref name="y"/> pushes the car down. A gamemode calls this from its tick;
    /// the value survives until the next <see cref="Drive"/> integrates it, so there is nothing
    /// to clear.
    /// </summary>
    [PluginVisible]
    public void AddImpulse(fix64 x, fix64 y, fix64 z)
    {
        for (var i = 0; i < 4; i++)
        {
            Scx[i] += x;
            Scy[i] += y;
            Scz[i] += z;
        }
    }

    /// <summary>
    /// Adds an impulse in the car's own frame: <paramref name="forward"/> along the nose,
    /// <paramref name="right"/> towards the car's right side, <paramref name="up"/> towards its
    /// roof. Model axes are +X right, +Y down and +Z forward, rotated by
    /// <see cref="ToWorldAxis"/> - the same transform the wheels use - so a flipped car kicks
    /// the way it visibly points.
    /// </summary>
    [PluginVisible]
    public void AddLocalImpulse(fix64 forward, fix64 right, fix64 up)
    {
        // Model +Z is the nose, +Y is down, and +X is the car's right: the follow camera sits
        // behind the car looking +Z, so screen-right is world +X. Only up needs negating.
        var axis = ToWorldAxis(right, -up, forward);
        AddImpulse(axis.X, axis.Y, axis.Z);
    }

    /// <summary>Adds a sideways/upward impulse in the car's frame; see the three-argument overload.</summary>
    [PluginVisible]
    public void AddLocalImpulse(fix64 right, fix64 up) => AddLocalImpulse(fix64.Zero, right, up);

    /// <summary>
    /// Rotates the car's heading (yaw) by <paramref name="degrees"/>, for gamemodes whose air
    /// steering turns the car rather than rolling it. Positive turns the way a player reads as
    /// "right": the nose swings towards the camera's right, the same direction
    /// <see cref="Control.Right"/> steers on the ground. Yaw itself increases counter-clockwise
    /// (the nose swings towards -X at yaw 0), hence the sign flip.
    /// </summary>
    [PluginVisible]
    public void TurnYaw(fix64 degrees)
    {
        if (Car is null)
            return;
        var yaw = Car.Rotation.Xz.Degrees;
        Car.Rotation = Car.Rotation with
        {
            Xz = f64AngleSingle.FromDegrees(yaw - degrees)
        };
    }

    /// <summary>
    /// Adds an acceleration along the car's actual nose, so a pitched or flipped car is pushed
    /// the way it points rather than the way a flat-car approximation says. Positive drives
    /// along the nose, negative reverses. <see cref="NoseDirection"/> is the axis it uses.
    /// </summary>
    [PluginVisible]
    public void AddForwardThrust(fix64 amount)
    {
        var nose = NoseDirection;
        AddImpulse(amount * nose.X, amount * nose.Y, amount * nose.Z);
    }

    /// <summary>
    /// The direction the car's nose points, in world space. Built from the car's rotation, not
    /// from wheel velocity: <c>Mxz</c> is derived from where the wheels are moving, so after a
    /// spin or a flip it no longer describes where the car faces, and anything driven along it
    /// (a boost, a steering assist) ends up pushing the wrong way.
    /// </summary>
    [PluginVisible]
    public f64Vector3 NoseDirection
    {
        get
        {
            // The nose is model +Z; ToWorldAxis applies the same transform the wheels use, so
            // this axis cannot disagree with the car's rendered heading.
            return ToWorldAxis(fix64.Zero, fix64.Zero, fix64.One);
        }
    }

    /// <summary>
    /// Rotates a model-space axis into world space with the same UMath.Rot sequence
    /// <see cref="Drive"/> uses for the wheel contact points: xy by Pxy, yz by Pzy, then xz by
    /// yaw. Sharing the transform is what keeps these axes agreeing with what the car renders.
    /// </summary>
    private f64Vector3 ToWorldAxis(fix64 modelX, fix64 modelY, fix64 modelZ)
    {
        Span<fix64> x = [modelX];
        Span<fix64> y = [modelY];
        Span<fix64> z = [modelZ];

        UMath.Rot(x, y, fix64.Zero, fix64.Zero, Pxy, 1);
        UMath.Rot(y, z, fix64.Zero, fix64.Zero, Pzy, 1);
        UMath.Rot(x, z, fix64.Zero, fix64.Zero, Car?.Rotation.Xz.Degrees ?? fix64.Zero, 1);

        return new f64Vector3(x[0], y[0], z[0]);
    }

    /// <summary>
    /// Rotates a model-space offset (car frame: +X right, +Y down, +Z nose) into world space with
    /// the same <see cref="UMath.Rot"/> sequence <see cref="Drive"/> applies to the wheel contact
    /// points, so the result agrees with where the car renders, including tipped and flipped.
    /// </summary>
    [PluginVisible]
    public f64Vector3 ModelOffsetToWorld(f64Vector3 model) => ToWorldAxis(model.X, model.Y, model.Z);

    /// <summary>
    /// The average wheel velocity projected onto the nose, signed: negative when moving
    /// backwards. A gamemode caps a boost against this so thrust stops accelerating at a top
    /// speed instead of compounding forever.
    /// </summary>
    [PluginVisible]
    public fix64 ForwardSpeed
    {
        get
        {
            var nose = NoseDirection;
            var vx = (Scx[0] + Scx[1] + Scx[2] + Scx[3]) * fix64.Quarter;
            var vy = (Scy[0] + Scy[1] + Scy[2] + Scy[3]) * fix64.Quarter;
            var vz = (Scz[0] + Scz[1] + Scz[2] + Scz[3]) * fix64.Quarter;

            return vx * nose.X + vy * nose.Y + vz * nose.Z;
        }
    }

    // Host-only, deliberately not [PluginVisible]: a subscriber's delegate is stored in this
    // car, which outlives the gamemode that subscribed, so nothing could release it. Gamemodes
    // act from their tick; the host arms and observes steps from here.

    /// <summary>Raised at the top of <see cref="Drive"/>, before any physics is applied.</summary>
    public event Action<CarPhysics>? PreStep;

    /// <summary>Raised at the end of <see cref="Drive"/>, once contact and position are resolved.</summary>
    public event Action<CarPhysics>? PostStep;

    private void RecordStageImpact(CollisionShapeRef shape, f64Vector3 impulse, f64Vector3 velocity)
    {
        if (Car is { DamagesStageObjects: false })
            return;
        if (shape.Owner is not { DestructionId: >= 0, IsDestroyed: false } obj)
            return;
        if (BackendStage.ImpactDamage(impulse) == 0)
            return;
        if (!_stageImpacts.TryGetValue(obj.DestructionId, out var previous)
            || impulse.LengthNoOverflow() > previous.Impulse.LengthNoOverflow())
            _stageImpacts[obj.DestructionId] = new StageImpact
            {
                PieceId = obj.DestructionId, Impulse = impulse, Velocity = velocity
            };
    }

    private void RecordStageSurfaceImpact(CollisionShapeRef shape, f64Vector3 velocity, f64Vector3 normal)
    {
        var intoSurface = f64Vector3.Dot(velocity, normal);
        if (intoSurface < 0)
            RecordStageImpact(shape, normal * intoSurface, velocity);
    }

    public bool IsGroundScraping { get; private set; }

    /// <summary>
    /// Summed wheel velocity (X, Y, Z) of the four wheels.
    /// </summary>
    [PluginVisible]
    public f64Vector3 SummedWheelVelocity => new(
        Scx[0] + Scx[1] + Scx[2] + Scx[3],
        Scy[0] + Scy[1] + Scy[2] + Scy[3],
        Scz[0] + Scz[1] + Scz[2] + Scz[3]
    );

    // Ordered wheel pairs on the dominant car, excluding historical replays.
    internal event Action<int, int, fix64, fix64, fix64, fix64>? WheelContact;
    public event EventHandler<CrashSoundEvent>? SfxPlayCrash;
    public event EventHandler<(SurfaceType i, float f)>? SfxPlaySkid;
    public event EventHandler<(int i, int i2, int i3)>? SfxPlayScrape;
    public event EventHandler<(int i, int i2, int i3)>? SfxPlayGscrape;
    public event EventHandler<float>? PowerUp;

    private readonly record struct CrashContactContext(int OtherCar, int OtherPoint, Vector3 Position);

    private readonly struct CrashContactScope : IDisposable
    {
        private readonly CarPhysics _first;
        private readonly CarPhysics _second;
        private readonly CrashContactContext? _firstPrevious;
        private readonly CrashContactContext? _secondPrevious;
        private readonly bool _includeSecond;

        public CrashContactScope(
            CarPhysics first,
            int point,
            CarPhysics second,
            int otherPoint,
            Vector3 position,
            bool includeSecond = true
        )
        {
            _first = first;
            _second = second;
            _includeSecond = includeSecond;
            _firstPrevious = first._crashContact;
            _secondPrevious = second._crashContact;
            first._crashContact = new(second.Im, otherPoint, position);
            if (includeSecond)
                second._crashContact = new(first.Im, point, position);
        }

        public void Dispose()
        {
            _first._crashContact = _firstPrevious;
            if (_includeSecond)
                _second._crashContact = _secondPrevious;
        }
    }

    internal void ReplayCrashSound(CrashSoundEvent crash) => SfxPlayCrash?.Invoke(this, crash);

    internal void SetReplayContact(bool grounded, bool groundScraping)
    {
        Grounded = grounded;
        IsGroundScraping = groundScraping;
    }

    private void EmitCrashSound(int point, float strength, int kind, ContO car, int surface = -1, Vector3? position = null)
    {
        if (_replayingPrediction)
            return;
        var contact = _crashContact is { } pair
            ? CrashSoundContact.Cars(Im, point, pair.OtherCar, pair.OtherPoint)
            : CrashSoundContact.Obstacle(Im, point, surface);
        var location = _crashContact?.Position ?? position ?? new Vector3((float)car.X, (float)car.Y, (float)car.Z);
        SfxPlayCrash?.Invoke(this, new CrashSoundEvent(contact, location, strength, kind));
    }

    [PluginVisible] private static f64Vector3 Up => new(0, -1, 0);
    [PluginVisible] private static f64Vector3 Forward => new(0, 0, 1);
    [PluginVisible] private static f64Vector3 Right => new(1, 0, 0);

    internal static (fix64 Pxy, fix64 Pzy, bool GimbalLocked) FitTerrainAngles(
        f64Vector3 normal,
        fix64 yaw,
        fix64 currentPxy,
        fix64 currentPzy
    )
    {
        static fix64 Unwrap(fix64 angle, fix64 reference)
        {
            while (angle - reference > 180)
                angle -= 360;
            while (angle - reference < -180)
                angle += 360;

            return angle;
        }

        var cosYaw = UMath.Cos(yaw);
        var sinYaw = UMath.Sin(yaw);
        var sinP = normal.X * cosYaw + normal.Z * sinYaw;
        var cosPsinZ = normal.X * sinYaw - normal.Z * cosYaw;
        var cosPcosZ = -normal.Y;
        var absCosP = fix64.Sqrt(cosPcosZ * cosPcosZ + cosPsinZ * cosPsinZ);
        var signedCosP = cosPcosZ * UMath.Cos(currentPzy) + cosPsinZ * UMath.Sin(currentPzy);
        var cosP = signedCosP < fix64.Zero ? -absCosP : absCosP;
        var gimbalLocked = absCosP < (fix64)0.15f;

        var fittedPxy = Unwrap(fix64.Atan2(sinP, cosP) * fix64.RadToDeg, currentPxy);
        var fittedPzy = currentPzy;

        if (!gimbalLocked)
        {
            var sinZ = cosPsinZ / cosP;
            var cosZ = cosPcosZ / cosP;
            fittedPzy = Unwrap(fix64.Atan2(sinZ, cosZ) * fix64.RadToDeg, currentPzy);
        }

        return (fittedPxy, fittedPzy, gimbalLocked);
    }

    public CarPhysics(CarStats stat, int im, bool isClientPlayer)
    {
        Stat = stat;
        Im = im;
        IsClientPlayer = isClientPlayer;
    }

    private int? _statSeed;
    private CarStats? _variedRecharged;

    /// <summary>
    /// Applies a ranked run's stat variation. Call it once, before the first drive, for the player's
    /// car and for a ghost of a seeded run.
    /// </summary>
    [PluginVisible]
    public void VaryStats(int seed)
    {
        _statSeed = seed;
        Stat = StatVariation.Apply(Stat, seed);
    }

    private CarModifiers? _modifiers;
    private CarStats? _modifiedRecharged;

    /// <summary>True while only drowning can waste the car.</summary>
    internal bool IsInvulnerable => _modifiers is { Invulnerable: true };

    internal void SetModifiers(CarModifiers? modifiers, CarStats stat)
    {
        if (Stat.Maxmag > 0 && !Wasted)
            DamagePoints = (int)Math.Min((double)DamagePoints / Stat.Maxmag * stat.Maxmag, stat.Maxmag);
        _modifiers = modifiers;
        _modifiedRecharged = null;
        Stat = stat;
        _hasEffective = false;
    }

    /// <summary>
    /// Carries on from another car where it is: same speed, heading, tilt, power and share of damage.
    /// </summary>
    internal void TakeOver(CarPhysics previous, bool repaired)
    {
        Scx = previous.Scx;
        Scy = previous.Scy;
        Scz = previous.Scz;
        Speed = previous.Speed;
        Mxz = previous.Mxz;
        Cxz = previous.Cxz;
        StaticCameraXz = previous.StaticCameraXz;
        Pxy = previous.Pxy;
        Pzy = previous.Pzy;
        _dbgPxy = Pxy;
        _dbgPzy = Pzy;
        _dbgXz = previous._dbgXz;
        Mtouch = previous.Mtouch;
        Wtouch = previous.Wtouch;
        Gtouch = previous.Gtouch;
        LatestStunt = previous.LatestStunt;
        if (!previous.Wasted)
            TakeOverFlight(previous);

        if (repaired)
            return;
        Power = previous.Power;
        _xtpower = previous._xtpower;
        Wasted = previous.Wasted;
        Cntdest = previous.Cntdest;
        Drowned = previous.Drowned;
        LastDamageFrom = previous.LastDamageFrom;
        DamagePoints = Wasted || previous.Stat.Maxmag <= 0
            ? Wasted ? Stat.Maxmag : 0
            : (int)((double)previous.DamagePoints / previous.Stat.Maxmag * Stat.Maxmag);
    }

    /// <summary>
    /// A stunt only starts when the handbrake is pressed in the air, so a car swapped in the middle of one
    /// would have no air control until it lands.
    /// </summary>
    private void TakeOverFlight(CarPhysics previous)
    {
        StuntState = previous.StuntState;
        Pushed = previous.Pushed;
        PressUp = previous.PressUp;
        PressDown = previous.PressDown;
        PressLeft = previous.PressLeft;
        PressRight = previous.PressRight;
        UpComponent = previous.UpComponent;
        DownComponent = previous.DownComponent;
        LeftComponent = previous.LeftComponent;
        RightComponent = previous.RightComponent;
        TotalStuntXy = previous.TotalStuntXy;
        TotalStuntZy = previous.TotalStuntZy;
        TotalStuntXz = previous.TotalStuntXz;
        _tabletopXyOrigin = previous._tabletopXyOrigin;
        _tabletopZyOrigin = previous._tabletopZyOrigin;
        ForwardTabletop = previous.ForwardTabletop;
        BackwardsTabletop = previous.BackwardsTabletop;
        RightTabletop = previous.RightTabletop;
        TabletopCounter = previous.TabletopCounter;
        CapsizedCounter = previous.CapsizedCounter;
        BadLanding = previous.BadLanding;
        Surfing = previous.Surfing;
        _surfCount = previous._surfCount;
        _lxz = previous._lxz;
    }

    public EffectiveStats Effective => _effective;

    private EffectiveStats GetEffective(BackendStage stage)
    {
        if (!_hasEffective || _effectiveStage != stage)
        {
            _effective = EffectiveStats.From(Stat, stage.Physics, DamagePoints);
            _hasEffective = true;
            _effectiveStage = stage;
        }

        return _effective;
    }

    /// <summary>Collision damage scale from the stage's <c>dam()</c> directive.</summary>
    private static fix64 StageDamage(BackendStage stage) => (fix64)stage.Physics.Damage;

    public void Collide(BackendCar self, CarPhysics othermad, BackendCar other, BackendStage stage)
        => CollideBoth(self, other, stage);

    /// <summary>Whether this car hit the other one, as opposed to being hit by it.</summary>
    internal bool CollideBoth(BackendCar self, BackendCar other, BackendStage stage)
        => CollideInternal(self, other.CarPhysics, other, stage, applyToOther: true);

    // Only the dominant direction can report an impact.
    internal bool CollideLocalSide(BackendCar self, BackendCar other, BackendStage stage, bool localLeft)
        => CollideInternal(self, other.CarPhysics, other, stage, !localLeft, localLeft);

    private bool CollideInternal(
        BackendCar self,
        CarPhysics othermad,
        BackendCar other,
        BackendStage stage,
        bool applyToOther,
        bool applyToSelf = true,
        bool historical = false
    )
    {
        ContO conto = new ContO(self);
        ContO otherconto = new ContO(other);

        static RemotePose ContactPose(BackendCar car, in ContO body, bool local, bool historical)
        {
            if (historical)
                return car.RemoteCollisionPose!.Value;
            if (!local && car.RemoteCollisionPose is { } shown)
                return car.RemotePrediction?.ContactPose(shown) ?? shown;

            return new RemotePose(body.X, body.Y, body.Z, body.Xz, body.Xy, body.Zy);
        }

        var left = ContactPose(self, conto, applyToSelf, historical);
        var right = ContactPose(other, otherconto, applyToOther, historical);

        var random = new DeterministicRandom(
            (ulong)(left.X.rawValue
                    ^ right.X.rawValue
                    ^ left.Z.rawValue
                    ^ right.Z.rawValue
                    ^ left.Y.rawValue
                    ^ right.Y.rawValue)
        );

        var wheelx = new InlineArray4<fix64>();
        var wheely = new InlineArray4<fix64>();
        var wheelz = new InlineArray4<fix64>();
        var otherwheelx = new InlineArray4<fix64>();
        var otherwheely = new InlineArray4<fix64>();
        var otherwheelz = new InlineArray4<fix64>();

        // No hypergliding fixes are needed here because this is only called during collisions
        // however we need this code or else sparks will come out of the wrong place
        var bottomy = GetBottomY(this, conto);
        var otherbottomy = GetBottomY(othermad, otherconto);

        var wheelGround = GetWheelGround(this, conto, bottomy);
        var otherWheelGround = GetWheelGround(othermad, otherconto, otherbottomy);

        var physics = stage.Physics;
        var recoil = (fix64)physics.Recoil;
        var maxHit = (fix64)physics.MaxHit;
        var ownStats = applyToSelf || historical ? _effective : EffectiveStats.From(Stat, stage.Physics, DamagePoints);
        var otherStats = historical ? othermad._effective : applyToOther ? othermad.GetEffective(stage)
            : EffectiveStats.From(othermad.Stat, stage.Physics, othermad.DamagePoints);

        for (var i1 = 0; i1 < 4; i1++)
        {
            wheelx[i1] = left.X + conto.Keyx[i1];
            wheely[i1] = left.Y + bottomy;
            wheelz[i1] = left.Z + conto.Keyz[i1];
            otherwheelx[i1] = right.X + otherconto.Keyx[i1];
            otherwheely[i1] = right.Y + bottomy;
            otherwheelz[i1] = right.Z + otherconto.Keyz[i1];
        }

        UMath.Rot(wheelx, wheely, left.X, left.Y, left.Pxy, 4);
        UMath.Rot(wheely, wheelz, left.Y, left.Z, left.Pzy, 4);
        UMath.Rot(wheelx, wheelz, left.X, left.Z, left.Xz, 4);
        UMath.Rot(otherwheelx, otherwheely, right.X, right.Y, right.Pxy, 4);
        UMath.Rot(otherwheely, otherwheelz, right.Y, right.Z, right.Pzy, 4);
        UMath.Rot(otherwheelx, otherwheelz, right.X, right.Z, right.Xz, 4);

        if (!historical
            && UMath.Rpy(left.X, right.X, left.Y, right.Y, left.Z, right.Z)
            < (conto.MaxR * conto.MaxR + otherconto.MaxR * otherconto.MaxR) * (fix64)1.5f)
        {
            if (!_caught[othermad.Im] && (Speed != 0 || othermad.Speed != 0))
            {
                var ownMoment = fix64.Abs(Power * Speed * ownStats.Moment);
                var otherMoment = fix64.Abs(othermad.Power * othermad.Speed * otherStats.Moment);

                if (fix64.Abs(ownMoment - otherMoment) > (fix64)0.001f)
                {
                    _dominate[othermad.Im] = ownMoment > otherMoment;
                }
                else
                {
                    _dominate[othermad.Im] = ownStats.Moment > otherStats.Moment;
                }

                _caught[othermad.Im] = true;
            }
        }
        else if (!historical && _caught[othermad.Im])
        {
            _caught[othermad.Im] = false;
        }

        var totalOtherDamage = 0;
        var totalOwnDamage = 0;
        var contact = false;

        if (historical || _dominate[othermad.Im])
        {
            // Revlift is the same for every contact this tick; hoist it so both damage
            // branches use one value (mirrors the original's constant Stat.Revlift).
            var liftY = ownStats.Revlift * recoil;
            // Subsequent wheel contacts see the preceding impulses, even on the read-only side.
            var prediction = historical ? null : !applyToSelf ? self.RemotePrediction
                : !applyToOther ? other.RemotePrediction : null;
            var remoteX = !applyToSelf ? Scx : !applyToOther ? othermad.Scx : default;
            var remoteZ = !applyToSelf ? Scz : !applyToOther ? othermad.Scz : default;
            prediction?.GetContactWheels(ref remoteX, ref remoteZ);
            var remoteLift = fix64.Zero;
            ref var ownX = ref (applyToSelf ? ref Scx : ref remoteX);
            ref var ownZ = ref (applyToSelf ? ref Scz : ref remoteZ);
            ref var otherX = ref (applyToOther ? ref othermad.Scx : ref remoteX);
            ref var otherZ = ref (applyToOther ? ref othermad.Scz : ref remoteZ);
            // The original applies every vertical collision impulse once per contacting wheel
            // pair (Mad.colide), including the uneven 2-4x kicks from overlapping wheels; the
            // tilt they caused here is prevented in the plane fit below, which only orients
            // from wheels actually on a surface. Do not gate these per wheel: a gate caps the
            // kick at 1x, and the per-tick vertical traction (grip) erases a 1x kick before it
            // lifts, which read as "cars glued to the ground".
            var a = ownZ[0] - otherZ[0] + ownZ[1] - otherZ[1] + ownZ[2] - otherZ[2] + ownZ[3] - otherZ[3];
            var b = ownX[0] - otherX[0] + ownX[1] - otherX[1] + ownX[2] - otherX[2] + ownX[3] - otherX[3];
            var impactMagnitude = (int)((a * a + b * b) / 16);
            const int impactExtraRdius = 7000;

            for (var wheel = 0; wheel < 4; wheel++)
            {
                for (var otherwheel = 0; otherwheel < 4; otherwheel++)
                {
                    if (UMath.Rpy(
                        wheelx[wheel],
                        otherwheelx[otherwheel],
                        wheely[wheel],
                        otherwheely[otherwheel],
                        wheelz[wheel],
                        otherwheelz[otherwheel]
                    )
                        < (impactMagnitude + impactExtraRdius) * (othermad.Stat.Comprad + Stat.Comprad))
                    {
                        if (!historical)
                            WheelContact?.Invoke(
                                wheel,
                                otherwheel,
                                ownX[wheel] * ownStats.Moment,
                                otherX[otherwheel] * otherStats.Moment,
                                ownZ[wheel] * ownStats.Moment,
                                otherZ[otherwheel] * otherStats.Moment
                            );
                        // Both cars and damage axes report the same contact to the audio queue.
                        using var soundContact = new CrashContactScope(
                            this,
                            wheel,
                            othermad,
                            otherwheel,
                            new Vector3(
                                ((float)wheelx[wheel] + (float)otherwheelx[otherwheel]) * 0.5f,
                                ((float)wheely[wheel] + (float)otherwheely[otherwheel]) * 0.5f,
                                ((float)wheelz[wheel] + (float)otherwheelz[otherwheel]) * 0.5f
                            ),
                            applyToOther
                        );

                        if (fix64.Abs(ownX[wheel] * ownStats.Moment) > fix64.Abs(otherX[otherwheel] * otherStats.Moment))
                        {
                            var f130 = otherX[otherwheel] * ownStats.Revpush * recoil;

                            if (f130 > maxHit)
                            {
                                f130 = maxHit;
                            }

                            if (f130 < -maxHit)
                            {
                                f130 = -maxHit;
                            }

                            var f131 = ownX[wheel] * ownStats.Push;

                            if (f131 > maxHit)
                            {
                                f131 = maxHit;
                            }

                            if (f131 < -maxHit)
                            {
                                f131 = -maxHit;
                            }

                            otherX[otherwheel] += f131;
                            contact |= f131 != 0 || f130 != 0 || liftY != 0;
                            if (!applyToOther)
                                EmitRemoteImpact(wheel, f131 * ownStats.Moment, othermad.Stat.Dammult, conto);
                            else if (!applyToSelf)
                                othermad.EmitRemoteImpact(otherwheel, -f130 * ownStats.Moment, Stat.Dammult, otherconto);

                            if (applyToOther)
                            {
                                if (IsClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = true;
                                }

                                totalOtherDamage += othermad.Regx(
                                    otherwheel,
                                    f131 * ownStats.Moment,
                                    otherconto,
                                    random,
                                    Im
                                );

                                if (othermad._collidingWithClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = false;
                                }
                            }

                            ownX[wheel] -= f130;

                            if (applyToSelf)
                            {
                                totalOwnDamage += Regx(wheel, -f130 * ownStats.Moment, conto, random);
                                Scy[wheel] -= liftY;
                            }
                            else
                                remoteLift += liftY;

                            // The skipped spark still consumes a draw before the next wheel pair.
                            if (!applyToOther)
                                random.Next(2);
                            else
                            {
                                if (IsClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = true;
                                }

                                totalOtherDamage += othermad.Regy(
                                    otherwheel,
                                    liftY * 7,
                                    otherconto,
                                    random,
                                    sourceCar: Im
                                );

                                if (othermad._collidingWithClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = false;
                                }

                                if (random.Next(2) == 0 && !othermad._replayingPrediction)
                                {
                                    otherconto.Spark(
                                        (wheelx[wheel] + otherwheelx[otherwheel]) * fix64.Half,
                                        (wheely[wheel] + otherwheely[otherwheel]) * fix64.Half,
                                        (wheelz[wheel] + otherwheelz[otherwheel]) * fix64.Half,
                                        (othermad.Scx[otherwheel] + Scx[wheel]) * fix64.Quarter,
                                        (othermad.Scy[otherwheel] + Scy[wheel]) * fix64.Quarter,
                                        (othermad.Scz[otherwheel] + Scz[wheel]) * fix64.Quarter,
                                        2,
                                        (wheelGround + otherWheelGround) / 2
                                    );
                                }
                            }
                        }

                        if (fix64.Abs(ownZ[wheel] * ownStats.Moment) > fix64.Abs(otherZ[otherwheel] * otherStats.Moment))
                        {
                            var f132 = otherZ[otherwheel] * ownStats.Revpush * recoil;

                            if (f132 > maxHit)
                            {
                                f132 = maxHit;
                            }

                            if (f132 < -maxHit)
                            {
                                f132 = -maxHit;
                            }

                            var f133 = ownZ[wheel] * ownStats.Push;

                            if (f133 > maxHit)
                            {
                                f133 = maxHit;
                            }

                            if (f133 < -maxHit)
                            {
                                f133 = -maxHit;
                            }

                            otherZ[otherwheel] += f133;
                            contact |= f133 != 0 || f132 != 0 || liftY != 0;
                            if (!applyToOther)
                                EmitRemoteImpact(wheel, f133 * ownStats.Moment, othermad.Stat.Dammult, conto);
                            else if (!applyToSelf)
                                othermad.EmitRemoteImpact(otherwheel, -f132 * ownStats.Moment, Stat.Dammult, otherconto);

                            if (applyToOther)
                            {
                                if (IsClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = true;
                                }

                                totalOtherDamage += othermad.Regz(
                                    otherwheel,
                                    f133 * ownStats.Moment,
                                    otherconto,
                                    random,
                                    -1,
                                    null,
                                    Im
                                );

                                if (othermad._collidingWithClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = false;
                                }
                            }

                            ownZ[wheel] -= f132;

                            if (applyToSelf)
                            {
                                totalOwnDamage += Regz(wheel, -f132 * ownStats.Moment, conto, random);
                                Scy[wheel] -= liftY;
                            }
                            else
                                remoteLift += liftY;

                            // The skipped spark still consumes a draw before the next wheel pair.
                            if (!applyToOther)
                                random.Next(2);
                            else
                            {
                                if (IsClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = true;
                                }

                                totalOtherDamage += othermad.Regy(
                                    otherwheel,
                                    liftY * 7,
                                    otherconto,
                                    random,
                                    sourceCar: Im
                                );

                                if (othermad._collidingWithClientPlayer)
                                {
                                    othermad._collidingWithClientPlayer = false;
                                }

                                if (random.Next(2) == 0 && !othermad._replayingPrediction)
                                {
                                    otherconto.Spark(
                                        (wheelx[wheel] + otherwheelx[otherwheel]) * fix64.Half,
                                        (wheely[wheel] + otherwheely[otherwheel]) * fix64.Half,
                                        (wheelz[wheel] + otherwheelz[otherwheel]) * fix64.Half,
                                        (othermad.Scx[otherwheel] + Scx[wheel]) * fix64.Quarter,
                                        (othermad.Scy[otherwheel] + Scy[wheel]) * fix64.Quarter,
                                        (othermad.Scz[otherwheel] + Scz[wheel]) * fix64.Quarter,
                                        2,
                                        (wheelGround + otherWheelGround) / 2
                                    );
                                }
                            }
                        }

                        if (applyToOther && IsClientPlayer)
                        {
                            othermad.Lastcolido = 70;
                        }

                        if (applyToSelf && othermad.IsClientPlayer)
                        {
                            Lastcolido = 70;
                        }

                        contact |= ownStats.Lift != 0;
                        if (applyToOther)
                            othermad.Scy[otherwheel] -= ownStats.Lift;
                        else
                            remoteLift += ownStats.Lift;

                        if (applyToOther && impactMagnitude >= 100 && ownStats.Lift != 0)
                            othermad.RecordDamageSource(Im);
                    }
                }
            }

            if (contact && prediction != null)
                prediction.RecordImpact(
                    remoteX,
                    remoteZ,
                    remoteLift,
                    applyToSelf ? othermad : this,
                    applyToSelf ? otherStats.Grip : ownStats.Grip
                );
        }

        return contact;
    }

    // Substitute only solver inputs. Damage, credit and effects go directly to the live local car.
    private readonly struct CollisionInputs(BackendCar car)
    {
        private readonly SafeInlineArray4<fix64> _x = car.CarPhysics.Scx;
        private readonly SafeInlineArray4<fix64> _y = car.CarPhysics.Scy;
        private readonly SafeInlineArray4<fix64> _z = car.CarPhysics.Scz;
        private readonly bool _touch = car.CarPhysics.Mtouch;
        private readonly bool _landing = car.CarPhysics.BadLanding;
        private readonly EffectiveStats _stats = car.CarPhysics._effective;
        private readonly RemotePose? _pose = car.RemoteCollisionPose;
        private readonly f64Euler _rotation = car.Rotation;

        public void Load(in CarFrame frame, BackendStage stage)
        {
            var p = car.CarPhysics;
            var pose = RemotePose.FromCarFrame(frame);
            car.RemoteCollisionPose = pose;
            car.Rotation = new f64Euler(
                f64AngleSingle.FromDegrees(pose.Xz),
                f64AngleSingle.FromDegrees(pose.Pzy),
                f64AngleSingle.FromDegrees(pose.Pxy)
            );
            p._effective = EffectiveStats.From(p.Stat, stage.Physics, frame.Damage);
            p.Mtouch = frame.TheBitFlags.Mtouch;
            p.BadLanding = frame.TheBitFlags.BadLanding;

            for (var i = 0; i < 4; i++)
            {
                p.Scx[i] = frame.WheelVelocities.Scx[i];
                p.Scy[i] = frame.WheelVelocities.Scy[i];
                p.Scz[i] = frame.WheelVelocities.Scz[i];
            }
        }

        public void Restore(in CarFrame frame, bool preserveVelocity = false)
        {
            var p = car.CarPhysics;
            car.RemoteCollisionPose = _pose;
            car.Rotation = _rotation;
            p._effective = _stats;
            p.Mtouch = _touch;
            p.BadLanding = _landing;

            if (preserveVelocity)
            {
                p.Scx = _x;
                p.Scy = _y;
                p.Scz = _z;

                return;
            }

            for (var i = 0; i < 4; i++)
            {
                p.Scx[i] = _x[i] + (p.Scx[i] - frame.WheelVelocities.Scx[i]);
                p.Scy[i] = _y[i] + (p.Scy[i] - frame.WheelVelocities.Scy[i]);
                p.Scz[i] = _z[i] + (p.Scz[i] - frame.WheelVelocities.Scz[i]);
            }
        }
    }

    internal bool ApplyHistoricalCollisionDelta(
        BackendCar local,
        BackendCar remote,
        in CarFrame localFrame,
        in CarFrame remoteFrame,
        bool localDominant,
        BackendStage stage,
        PhysicsController.PredictedImpact? prediction = null
    )
    {
        var localInputs = new CollisionInputs(local);
        var remoteInputs = new CollisionInputs(remote);
        var before = DamagePoints;
        var effects = (RoofDamage, _numRoofDamage, Shakedam, Lastcolido);
        bool contact;
        int confirmed;
        var residual = default(PhysicsController.WheelImpulse);

        try
        {
            localInputs.Load(localFrame, stage);
            remoteInputs.Load(remoteFrame, stage);
            _replayingPrediction = prediction.HasValue;
            contact = localDominant
                ? CollideInternal(local, remote.CarPhysics, remote, stage, false, true, historical: true)
                : remote.CarPhysics.CollideInternal(remote, this, local, stage, true, false, historical: true);
            confirmed = DamagePoints - before;

            if (contact && prediction?.Impulse.HasValue == true)
                residual = PhysicsController.WheelImpulse.Since(
                    this,
                    localFrame.WheelVelocities.Scx,
                    localFrame.WheelVelocities.Scz
                );
        }
        finally
        {
            _replayingPrediction = false;
            localInputs.Restore(localFrame, prediction.HasValue);
            remoteInputs.Restore(remoteFrame);

            if (prediction.HasValue)
            {
                (RoofDamage, _numRoofDamage, Shakedam, Lastcolido) = effects;
                DamagePoints = before;
            }
        }

        if (prediction is not { } predicted)
            return contact;

        if (!contact)
        {
            // The owner confirmed the report with frames that contain no wheel contact.
            // Undo the speculative damage and wheel impulse; never reapply them later.
            var reverted = false;

            if (predicted.Impulse is { } rejected)
            {
                for (var i = 0; i < 4; i++)
                {
                    Scx[i] -= rejected.X[i];
                    Scz[i] -= rejected.Z[i];
                    reverted |= rejected.X[i] != 0 || rejected.Z[i] != 0;
                }
            }

            if (predicted.Points != 0)
            {
                DamagePoints = Math.Max(0, DamagePoints - predicted.Points);
                reverted = true;
            }

            if (DamagePoints < Stat.Maxmag && !Wasted)
                Cntdest = 0;
            if (predicted.CreditBefore is int credit && LastDamageFrom == remote.CarPhysics.Im)
                LastDamageFrom = credit;

            return reverted;
        }

        var corrected = predicted.Impulse is { } impulse
                        && ApplyResidual(
                            ref residual,
                            ref impulse,
                            predicted.TranslationOnly,
                            fix64.Max(1, GetEffective(stage).Grip)
                        );

        DamagePoints += confirmed - predicted.Points;
        if (DamagePoints < Stat.Maxmag && !Wasted)
            Cntdest = 0;
        if (predicted.Points == 0 && DamagePoints > before)
            RecordDamageSource(remote.CarPhysics.Im);

        return DamagePoints != before || corrected;
    }

    private bool ApplyResidual(
        ref PhysicsController.WheelImpulse actual,
        ref PhysicsController.WheelImpulse predicted,
        bool translationOnly,
        fix64 limit
    )
    {
        static fix64 Mean(ref SafeInlineArray4<fix64> wheels)
            => (wheels[0] + wheels[1] + wheels[2] + wheels[3]) * fix64.Quarter;

        var x = Mean(ref actual.X) - Mean(ref predicted.X);
        var z = Mean(ref actual.Z) - Mean(ref predicted.Z);
        var largest = fix64.Max(fix64.Abs(x), fix64.Abs(z));
        var scale = largest > limit ? limit / largest : fix64.One;
        var meanX = x * scale;
        var meanZ = z * scale;

        // Preserve the bounded translation. Use the remaining grip for the differences
        // between wheels, scaling all four together so they don't add a second shove.
        var twist = translationOnly ? fix64.Zero : fix64.One;
        var roomX = fix64.Max(0, limit - fix64.Abs(meanX));
        var roomZ = fix64.Max(0, limit - fix64.Abs(meanZ));

        for (var i = 0; i < 4; i++)
        {
            actual.X[i] -= predicted.X[i] + x;
            actual.Z[i] -= predicted.Z[i] + z;
            var dx = fix64.Abs(actual.X[i]);
            var dz = fix64.Abs(actual.Z[i]);
            if (dx > roomX)
                twist = fix64.Min(twist, roomX / dx);
            if (dz > roomZ)
                twist = fix64.Min(twist, roomZ / dz);
        }

        var changed = false;

        for (var i = 0; i < 4; i++)
        {
            var dx = meanX + actual.X[i] * twist;
            var dz = meanZ + actual.Z[i] * twist;
            Scx[i] += dx;
            Scz[i] += dz;
            changed |= dx != 0 || dz != 0;
        }

        return changed;
    }

    internal fix64 WheelYawStep(ref SafeInlineArray4<fix64> x, ref SafeInlineArray4<fix64> z)
        => _tickRate
           * _forca
           * (z[0] * _nmlt - z[1] * _pmlt + z[2] * _pmlt - z[3] * _nmlt
              + x[0] * _pmlt
              + x[1] * _nmlt
              - x[2] * _nmlt
              - x[3] * _pmlt);

    internal static fix64 ClampWheelSpeeds(ref SafeInlineArray4<fix64> wheels)
    {
        var mean = (wheels[0] + wheels[1] + wheels[2] + wheels[3]) * fix64.Quarter;

        for (var i = 0; i < 4; i++)
        {
            if (wheels[i] - mean > 200)
                wheels[i] = mean + 200;
            else if (wheels[i] - mean < -200)
                wheels[i] = mean - 200;
        }

        return (wheels[0] + wheels[1] + wheels[2] + wheels[3]) * fix64.Quarter;
    }

    private int GetWheelGround(CarPhysics carPhysics, ContO conto, fix64 bottomy)
    {
        int wheelGround;

        if (World.IsHyperglidingEnabled && IsHyperglidingEnabled)
        {
            wheelGround = (int)((bottomy * _oneOverTickRate) * (fix64.One - _tickRate));

            if (!carPhysics.BadLanding)
            {
                wheelGround = -wheelGround;
            }
        }
        else
        {
            wheelGround = carPhysics.BadLanding ? carPhysics.Stat.Flipy + carPhysics.RoofDamage : -conto.Grat;
        }

        return wheelGround;
    }

    private fix64 GetBottomY(CarPhysics carPhysics, ContO conto)
    {
        fix64 bottomy;

        if (World.IsHyperglidingEnabled && IsHyperglidingEnabled)
        {
            if (carPhysics.BadLanding)
            {
                bottomy = (carPhysics.Stat.Flipy + carPhysics.RoofDamage) * _tickRate;
            }
            else
            {
                bottomy = conto.Grat * _tickRate;
            }
        }
        else
        {
            bottomy = 0;
        }

        return bottomy;
    }

    [PluginVisible] public bool IsHyperglidingEnabled { get; set; } = true;

    // Host-only, as PreStep: a plugin's handler here would outlive its own teardown.
    public event EventHandler? Distruct;

    public void bounceRebound(
        int wi,
        ContO conto,
        DeterministicRandom random,
        int soundSurface = -1,
        Vector3? soundPosition = null
    )
    {
        // part 1: the closer we are to 90/-90 in Pxy or Pzy, the bigger the bounce
        fix64 rebound = (fix64.Abs(UMath.Sin(Pxy)) + fix64.Abs(UMath.Sin(Pzy))) / (fix64)3;
        fix64 maxAngleRebound = (fix64)(0.4F); // capping at 0.4 doesn't do much, max is two thirds
        rebound = fix64.Min(rebound, maxAngleRebound);

        // part 2: the bigger the bounce stat, the bigger the bounce
        rebound += Stat.Bounce;
        fix64 minRebound = (fix64)(1.1F);
        rebound = fix64.Max(rebound, minRebound);

        Regy(wi, fix64.Abs(Scy[wi] * rebound), conto, random, soundSurface, soundPosition);
        // if scy is > 0 then we are going down, apply the rebound bounce
        if (Scy[wi] > 0)
            // we are subtracting scy * f_51 from scy
            // so, for example, if f_51 is 1.1 (which is the minimum bounce)
            // the result will be = scy - (1.1 * scy)
            // which is just 0.1 * scy
            // this also means the bigger the scy, the bigger the rebound
            // this means, unless the bounce stat is too high
            // f_51 will be below 2
            // which means the result will be some
            // c * scy
            // where c is below 1, leading to exponential decay in rebounds

            // I decided to rewrite this to the form which I think is most readable
            // but all three are equivalent
            // Scy[wi] -= fix64.Abs(Scy[wi] * rebound);
            // Scy[wi] -= Scy[wi] * rebound; // don't need the abs, both are always positive
            Scy[wi] = (fix64)(-1) * Scy[wi] * (rebound - fix64.One);
    }

    // One tick of wheel steering and spin.
    private void AdvanceWheelAngles(ContO conto, Control control)
    {
        var spin20 = 20 * Speed / (154 * Stat.Simag);

        if (spin20 > 20)
        {
            spin20 = 20;
        }

        conto.Wzy -= (spin20 * _tickRate); // maxine: remove int cast. i dont think it belongs here

        if (control.Right)
        {
            conto.WheelXz -= ((fix64)Stat.Turn * _tickRate);

            if (-Stat.TurnRadius > conto.WheelXz)
            {
                conto.WheelXz = -Stat.TurnRadius;
            }
        }

        if (control.Left)
        {
            conto.WheelXz += ((fix64)Stat.Turn * _tickRate);

            if (conto.WheelXz > Stat.TurnRadius)
            {
                conto.WheelXz = Stat.TurnRadius;
            }
        } //

        if (conto.WheelXz != 0 && !control.Left && !control.Right)
        {
            if (10 > fix64.Abs(Speed))
            {
                if (fix64.Abs(conto.WheelXz) == 1)
                {
                    conto.WheelXz = 0;
                }

                if (conto.WheelXz > 0)
                {
                    conto.WheelXz--; // tick rate for this stuff?
                }

                if (0 > conto.WheelXz)
                {
                    conto.WheelXz++;
                }
            }
            else
            {
                if (Stat.Turn * 2 > fix64.Abs(conto.WheelXz))
                {
                    conto.WheelXz = 0;
                }

                if (conto.WheelXz > 0)
                {
                    conto.WheelXz -= ((fix64)Stat.Turn * 2 * _tickRate);
                }

                if (0 > conto.WheelXz)
                {
                    conto.WheelXz += ((fix64)Stat.Turn * 2 * _tickRate);
                }
            }
        } //
    }

    public void Drive(Control control, BackendCar car, BackendStage stage)
    {
        if (DepartureReason.HasValue)
            Wasted = true;
        UpdateDamageCredit();
        // Damage and stage overrides change the collision response, so refresh them first.
        _effective = EffectiveStats.From(Stat, stage.Physics, DamagePoints);
        _hasEffective = true;
        _effectiveStage = stage;

        if (_modifiers is { FullPower: true })
            Power = 98;

        // A gamemode's per-tick arming point, before any physics runs: it can add impulses or
        // thrust from here and they are consumed by this very step.
        PreStep?.Invoke(this);

        // stats(): a stage with recharged stats swaps every car to its second stat set.

        if (stage.Physics.RechargedStats && Car?.Rad.RechargedStats is { } recharged)
        {
            if (_statSeed is { } seed)
                recharged = _variedRecharged ??= StatVariation.Apply(recharged, seed);
            if (_modifiers is { } modifiers)
                recharged = _modifiedRecharged ??= modifiers.Apply(recharged);

            if (Stat != recharged)
            {
                Stat = recharged;
                Car.Stats = recharged;
            }
        }

        var gravity = (fix64)stage.Physics.Gravity;
        ContO conto = new ContO(car);
        DeterministicRandom random = new((ulong)(conto.X.rawValue ^ conto.Y.rawValue ^ conto.Z.rawValue));

        FrameTrace.AddMessage($"position: {conto.X:0.00},{conto.Y:0.00},{conto.Z:0.00}");
        FrameTrace.AddMessage($"xz: {conto.Xz:0.00}, mxz: {Mxz:0.00}, lxz: {_lxz:0.00}, fxz: {_turnXz:0.00}, cxz: {Cxz:0.00}");
        FrameTrace.AddMessage($"xy: {conto.Xy:0.00}, pxy: {Pxy:0.00}, zy: {conto.Zy:0.00}, pzy: {Pzy:0.00}, xz: {conto.Xz:0.00}");
        FrameTrace.AddMessage(
            $"Travxz: {TotalStuntXz:0.00}, Travxy: {TotalStuntXy:0.00}, Travzy: {TotalStuntZy:0.00}, Surfing: {Surfing}"
        );
        bool wasGrounded = Gtouch;
        OnGroundPlane = false;
        IsGroundScraping = false;

        var xneg = 1;
        var zneg = 1;
        var zyinv = false;
        var revspeed = false;
        var hitVertical = false;
        BadLanding = false;
        if (!Mtouch)
            Mtcount++; //DS-addons: Bad landing hotfix
        fix64 zyangle;

        for (zyangle = fix64.Abs(Pzy); zyangle > 360; zyangle -= 360)
        {
            /* empty */
        }

        fix64 xyangle;

        for (xyangle = fix64.Abs(Pxy); xyangle > 360; xyangle -= 360)
        {
            /* empty */
        }

        fix64 zy;

        for (zy = fix64.Abs(Pzy); zy > 270; zy -= 360)
        {
        }

        zy = fix64.Abs(zy);

        if (zy > 90)
        {
            zyinv = true;
        }

        var xyinv = false;
        fix64 xy;

        for (xy = fix64.Abs(Pxy); xy > 270; xy -= 360)
        {
        }

        xy = fix64.Abs(xy);

        if (xy > 90)
        {
            xyinv = true;
            zneg = -1;
        }


        if (zyinv)
        {
            if (xyinv)
            {
                xyinv = false;
                revspeed = true;
            }
            else
            {
                xyinv = true;
                BadLanding = true;
            }

            xneg = -1;
        }
        else if (xyinv)
        {
            BadLanding = true;
        }

        // maxine: this controls hypergliding. to fix hypergliding, set to 0, then update wheelGround to prevent
        // car getting stuck in the ground
        // we multiply it by tickrate because the effect caused by hypergliding is applied every tick
        fix64 bottomy = GetBottomY(this, conto);

        control.Zyinv = zyinv;

        fix64 airx = 0;
        fix64 airz = 0;
        fix64 airy = 0;

        if (Mtouch)
        {
            StuntState = 0;
        }

        if (StuntState == 0)
        {
            StaticCameraXz = conto.Xz * xneg;
        }

        if (Wtouch)
        {
            if (StuntState == 2 || StuntState == -1)
            {
                StuntState = -1;

                if (control.Left)
                {
                    PressLeft = true;
                }

                if (control.Right)
                {
                    PressRight = true;
                }

                if (control.Up)
                {
                    PressUp = true;
                }

                if (control.Down)
                {
                    PressDown = true;
                }
            }

            UpComponent = 0;
            DownComponent = 0;
            LeftComponent = 0;
            RightComponent = 0;
        } //

        if (control.Handb)
        {
            if (!Pushed)
            {
                if (!Wtouch)
                {
                    if (StuntState == 0)
                    {
                        StuntState = 1;
                    }
                }
                else if (Gtouch)
                {
                    Pushed = true;
                }
            }
        }
        else
        {
            Pushed = false;
        }

        if (StuntState == 1)
        {
            // A bounce keeps the combo, but each takeoff can earn its own tabletop.
            _tabletopXyOrigin = TotalStuntXy;
            _tabletopZyOrigin = TotalStuntZy;

            var f13 = (Scy[0] + Scy[1] + Scy[2] + Scy[3]) * fix64.Quarter;

            for (var i14 = 0; i14 < 4; i14++)
            {
                Scy[i14] = f13;
            }

            StuntState = 2;
        } //

        if (!Wasted)
        {
            if (StuntState == 2)
            {
                if (control.Up)
                {
                    if (UpComponent == 0)
                    {
                        UpComponent = 10 + (Scy[0] + 50) / 20;

                        if (UpComponent < 5)
                        {
                            UpComponent = 5;
                        }

                        if (UpComponent > 10)
                        {
                            UpComponent = 10;
                        }

                        UpComponent *= Stat.Airs;
                    }

                    if (UpComponent < 20)
                    {
                        UpComponent += fix64.Half * Stat.Airs * _tickRate; //
                    }

                    airx = -Stat.Airc * UMath.Sin(conto.Xz) * zneg * _tickRate;
                    airz = Stat.Airc * UMath.Cos(conto.Xz) * zneg * _tickRate;
                }
                else if (UpComponent != 0 && UpComponent > -2)
                {
                    UpComponent -= fix64.Half * Stat.Airs * _tickRate; //
                }

                if (control.Down)
                {
                    if (DownComponent == 0)
                    {
                        DownComponent = 10 + (Scy[0] + 50) / 20;

                        if (DownComponent < 5)
                        {
                            DownComponent = 5;
                        }

                        if (DownComponent > 10)
                        {
                            DownComponent = 10;
                        }

                        DownComponent *= Stat.Airs;
                    }

                    if (DownComponent < 20)
                    {
                        DownComponent += fix64.Half * Stat.Airs * _tickRate; //
                    }

                    airy = -Stat.Airc * _tickRate;
                }
                else if (DownComponent != 0 && UpComponent > -2)
                {
                    DownComponent -= fix64.Half * Stat.Airs * _tickRate;
                } //

                if (control.Left)
                {
                    if (LeftComponent == 0)
                    {
                        LeftComponent = 5;
                    }

                    if (LeftComponent < 20) // maxine: scale to tickrate
                    {
                        LeftComponent += 2 * Stat.Airs * _tickRate; //
                    }

                    airx = -Stat.Airc * UMath.Cos(conto.Xz) * xneg * _tickRate;
                    airz = -Stat.Airc * UMath.Sin(conto.Xz) * xneg * _tickRate;
                }
                else if (LeftComponent > 0)
                {
                    LeftComponent -= 2 * Stat.Airs * _tickRate; //
                }

                if (control.Right) //
                {
                    if (RightComponent == 0)
                    {
                        RightComponent = 5;
                    }

                    if (RightComponent < 20) // maxine: scale to tickrate
                    {
                        RightComponent += 2 * Stat.Airs * _tickRate;
                    }

                    airx = Stat.Airc * UMath.Cos(conto.Xz) * xneg * _tickRate;
                    airz = Stat.Airc * UMath.Sin(conto.Xz) * xneg * _tickRate;
                }
                else if (RightComponent > 0) //
                {
                    RightComponent -= 2 * Stat.Airs * _tickRate;
                }

                Pzy = UMath.QuantizeTowardsZero((Pzy + (DownComponent - UpComponent) * UMath.Cos(Pxy) * _tickRate), _tickRate); //

                if (zyinv)
                {
                    conto.Xz = UMath.QuantizeTowardsZero(
                        conto.Xz + ((DownComponent - UpComponent) * UMath.Sin(Pxy) * _tickRate),
                        _tickRate
                    );
                }
                else
                {
                    conto.Xz = UMath.QuantizeTowardsZero(
                        conto.Xz - ((DownComponent - UpComponent) * UMath.Sin(Pxy) * _tickRate),
                        _tickRate
                    );
                }

                Pxy = UMath.QuantizeTowardsZero((Pxy + (RightComponent - LeftComponent) * _tickRate), _tickRate);
            }
            else
            {
                //
                var f15 = Power;

                if (f15 < 40)
                {
                    f15 = 40;
                }

                if (control.Down)
                {
                    if (Speed > 0)
                    {
                        Speed -= Stat.Handb / 2 * _tickRate;
                    }
                    else
                    {
                        var i16 = 0;

                        for (var i17 = 0; i17 < 2; i17++)
                        {
                            if (Speed <= -(Stat.Swits[i17] / 2 + f15 * Stat.Swits[i17] / 196))
                            {
                                i16++;
                            }
                        }

                        if (i16 != 2)
                        {
                            //
                            Speed -= (Stat.Acelf.AsSpan()[i16] * fix64.Half + f15 * Stat.Acelf.AsSpan()[i16] / 196) * _tickRate;
                        }
                        else
                        {
                            Speed = -(Stat.Swits[1] / 2 + f15 * Stat.Swits[1] / 196);
                        }
                    }
                }

                if (control.Up)
                {
                    if (Speed < 0) //
                    {
                        Speed += Stat.Handb * _tickRate;
                    }
                    else
                    {
                        var i18 = 0;

                        for (var i19 = 0; i19 < 3; i19++)
                        {
                            if (Speed >= Stat.Swits[i19] / 2 + f15 * Stat.Swits[i19] / 196)
                            {
                                i18++;
                            }
                        }

                        if (i18 != 3)
                        {
                            Speed += (Stat.Acelf.AsSpan()[i18] * fix64.Half + f15 * Stat.Acelf.AsSpan()[i18] / 196) * _tickRate;
                        }
                        else
                        {
                            Speed = Stat.Swits[2] / 2 + f15 * Stat.Swits[2] / 196;
                        }
                    }
                } //

                if (control.Handb && fix64.Abs(Speed) > Stat.Handb)
                {
                    if (Speed < 0)
                    {
                        Speed += Stat.Handb * _tickRate;
                    }
                    else
                    {
                        Speed -= Stat.Handb * _tickRate;
                    }
                } //

                if (StuntState == -1 && conto.Y < 100)
                {
                    if (control.Left)
                    {
                        if (!PressLeft)
                        {
                            if (LeftComponent == 0)
                            {
                                LeftComponent = 5 * Stat.Airs;
                            }

                            if (LeftComponent < 20)
                            {
                                LeftComponent += 2 * Stat.Airs * _tickRate;
                            }
                        }
                    } //
                    else
                    {
                        if (LeftComponent > 0)
                        {
                            LeftComponent -= 2 * Stat.Airs * _tickRate;
                        }

                        PressLeft = false;
                    } //

                    if (control.Right)
                    {
                        if (!PressRight)
                        {
                            if (RightComponent == 0)
                            {
                                RightComponent = 5 * Stat.Airs;
                            }

                            if (RightComponent < 20)
                            {
                                RightComponent += 2 * Stat.Airs * _tickRate;
                            }
                        } //
                    }
                    else
                    {
                        if (RightComponent > 0)
                        {
                            RightComponent -= 2 * Stat.Airs * _tickRate;
                        }

                        PressRight = false;
                    } //

                    if (control.Up)
                    {
                        if (!PressUp)
                        {
                            if (UpComponent == 0)
                            {
                                UpComponent = 5 * Stat.Airs;
                            }

                            if (UpComponent < 20)
                            {
                                UpComponent += 2 * Stat.Airs * _tickRate;
                            }
                        } //
                    }
                    else
                    {
                        if (UpComponent > 0)
                        {
                            UpComponent -= 2 * Stat.Airs * _tickRate;
                        }

                        PressUp = false;
                    }

                    if (control.Down)
                    {
                        if (!PressDown)
                        {
                            if (DownComponent == 0)
                            {
                                DownComponent = 5 * Stat.Airs;
                            }

                            if (DownComponent < 20)
                            {
                                DownComponent += 2 * Stat.Airs * _tickRate;
                            }
                        }
                    }
                    else
                    {
                        if (DownComponent > 0)
                        {
                            DownComponent -= 2 * Stat.Airs * _tickRate;
                        }

                        PressDown = false;
                    }

                    Pzy = UMath.QuantizeTowardsZero(
                        (Pzy + ((DownComponent - UpComponent) * UMath.Cos(Pxy)) * _tickRate),
                        _tickRate
                    );

                    if (zyinv)
                    {
                        conto.Xz = UMath.QuantizeTowardsZero(
                            conto.Xz + (((DownComponent - UpComponent) * UMath.Sin(Pxy)) * _tickRate),
                            _tickRate
                        );
                    }
                    else
                    {
                        conto.Xz = UMath.QuantizeTowardsZero(
                            conto.Xz - (((DownComponent - UpComponent) * UMath.Sin(Pxy)) * _tickRate),
                            _tickRate
                        );
                    }

                    Pxy = UMath.QuantizeTowardsZero((Pxy + (RightComponent - LeftComponent) * _tickRate), _tickRate);
                }
            }
        }

        AdvanceWheelAngles(conto, control);

        var speedSquared = Speed * Speed;
        var i21 = speedSquared != 0 ? (int)(3600 / speedSquared) : int.MaxValue;

        if (i21 < 5)
        {
            i21 = 5;
        }

        if (Speed < 0)
        {
            i21 = -i21;
        }

        if (Wtouch)
        {
            if (!BadLanding)
            {
                if (!control.Handb)
                {
                    _turnXz = conto.WheelXz / (i21 * 3);
                }
                else
                {
                    _turnXz = conto.WheelXz / i21;
                }

                conto.Xz += (conto.WheelXz / i21 * _tickRate);
            }

            Wtouch = false;
            Gtouch = false;
        }
        else
        {
            conto.Xz += (_turnXz * _tickRate);
        } //

        if (Speed > 30 || Speed < -100)
        {
            while (UMath.SafeAbs(Mxz - Cxz) > 180)
            {
                if (Cxz > Mxz)
                {
                    Cxz -= 360;
                }
                else if (Cxz < Mxz)
                {
                    Cxz += 360;
                }
            }

            //

            if (UMath.SafeAbs(Mxz - Cxz) < 30)
            {
                Cxz += (Mxz - Cxz) * fix64.Quarter * _tickRate; //
            }
            else
            {
                if (Cxz > Mxz)
                {
                    Cxz -= 10 * _tickRate;
                }

                if (Cxz < Mxz)
                {
                    Cxz += 10 * _tickRate;
                }
            }
        }


        var wheelx = new InlineArray4<fix64>();
        var wheelz = new InlineArray4<fix64>();
        var wheely = new InlineArray4<fix64>();

        for (var i24 = 0; i24 < 4; i24++)
        {
            wheelx[i24] = conto.Keyx[i24] + conto.X;
            wheely[i24] = bottomy + conto.Y;
            wheelz[i24] = conto.Z + conto.Keyz[i24];
            Scy[i24] += 7 * gravity * _tickRate;
        }

        UMath.Rot(wheelx, wheely, conto.X, conto.Y, Pxy, 4);
        UMath.Rot(wheely, wheelz, conto.Y, conto.Z, Pzy, 4);
        UMath.Rot(wheelx, wheelz, conto.X, conto.Z, conto.Xz, 4);
        var wasMtouch = false;
        var moveX = ClampWheelSpeeds(ref Scx) * _tickRate;
        var moveZ = ClampWheelSpeeds(ref Scz) * _tickRate;

        for (var wheelid = 0; wheelid < 4; wheelid++)
        {
            FrameTrace.AddMessage(
                $"Scx[{wheelid}]: {Scx[wheelid]:0.00}, Scz[{wheelid}]: {Scz[wheelid]:0.00}, Scy[{wheelid}]: {Scy[wheelid]:0.00}"
            );
        }

        for (var i29 = 0; i29 < 4; i29++)
        {
            wheely[i29] += Scy[i29] * _tickRate;
            wheelx[i29] += moveX;
            wheelz[i29] += moveZ;
        } //

        SurfaceType? trackSurface = null;
        var surfaceTracMul = fix64.One;

        foreach (var collidable in stage.RetrievePointCollidables(conto.X, conto.Z))
        {
            if (collidable.TryGetValue(out ShapeRamp placedRamp)
                && placedRamp.Surface is { } surface
                && surface.Contains(new f64Vector3(conto.X, conto.Y, conto.Z)))
            {
                trackSurface = collidable.SurfaceType;
                surfaceTracMul = collidable.TractionMultiplier;
            }
            else if (collidable.TryGetValue(out ShapeRoad boxRoad))
            {
                // bumps don't have rady defined so it is 0
                // the collision check that was here only checks x and z and allows y to be anything
                // this means if there is a floating road over a bumpy side road, you still hit the bumps on the road above
                // to fix this fix the bumpy side models to have some proper rady and propagate the rady value instead of 10^9
                var rad = new f64Vector3(boxRoad.Radius.X, 1000000000, boxRoad.Radius.Z);
                var trackersPosition = boxRoad.TrackersPosition;
                var contoXz = boxRoad.GameObjectXz;
                var contoPosition = boxRoad.GameObjectPosition;
                var position = new f64Vector3(conto.X, conto.Y, conto.Z);
                var theBox = new CollisionBox(rad, trackersPosition, contoXz, contoPosition);

                if (theBox.ResolveCollision(position) is not null)
                {
                    trackSurface = collidable.SurfaceType;
                    surfaceTracMul = collidable.TractionMultiplier;
                }
            }
        }

        var surfaceType = trackSurface ?? SurfaceType.OffRoad;
        // maxine: we counteract the reduced bottomy from hypergliding here
        int wheelGround = GetWheelGround(this, conto, bottomy);

        if (Mtouch)
        {
            // Jacher: 1/_tickrate for traction; Txz is set on previous tick so we need to scale
            var traction = _effective.Grip;
            traction -= fix64.Abs(Txz - conto.Xz) * (_oneOverTickRate) * Speed / 250;

            if (control.Handb)
            {
                traction -= fix64.Abs(Txz - conto.Xz) * (_oneOverTickRate) * 4;
            }

            if (traction < _effective.Grip)
            {
                if (Skid != 2)
                {
                    Skid = 1;
                }

                Speed -= Speed / 100 * _tickRate;
            } //
            else if (Skid == 1)
            {
                Skid = 2;
            }

            if (surfaceTracMul != fix64.One)
            {
                traction *= surfaceTracMul;
            }
            else if (surfaceType == SurfaceType.Road)
            {
                traction *= Stat.RoadGrip ?? 1;
            }
            else if (surfaceType == SurfaceType.OffTrack)
            {
                traction *= Stat.OffTrackGrip ?? (fix64)0.75f;
            }
            else if (surfaceType == SurfaceType.OffRoad)
            {
                traction *= Stat.OffRoadGrip ?? (fix64)0.55f;
            }

            var speedx = -(Speed * UMath.Sin(conto.Xz) * UMath.Cos(Pzy));
            var speedz = (Speed * UMath.Cos(conto.Xz) * UMath.Cos(Pzy));
            var speedy = -(Speed * UMath.Sin(Pzy));

            if (BadLanding || Wasted || Halted)
            {
                speedx = 0;
                speedz = 0;
                speedy = 0;
                traction = _effective.Grip / 5;
                Speed -= 2 * (Speed).Sign() * _tickRate;
            } //

            if (fix64.Abs(Speed) > _drag * _tickRate)
            {
                Speed -= _drag * Speed.Sign() * _tickRate;
            }
            else
            {
                Speed = 0;
            }

            if (Cn == 8 && traction < 5)
            {
                traction = 5;
            }

            if (traction < 1)
            {
                traction = 1;
            } //

            fix64 minTraction = 1;
            traction = fix64.Max(traction, minTraction);

            for (var j = 0; j < 4; j++)
            {
                // maxine: traction fixes by Jacher. done slightly different but same result

                if (fix64.Abs(Scx[j] - speedx) > traction * _tickRate)
                {
                    Scx[j] += traction * (speedx - Scx[j]).Sign() * _tickRate;
                }
                else
                {
                    Scx[j] = speedx;
                }

                if (fix64.Abs(Scz[j] - speedz) > traction * _tickRate)
                {
                    Scz[j] += traction * (speedz - Scz[j]).Sign() * _tickRate;
                }
                else
                {
                    Scz[j] = speedz;
                }

                if (fix64.Abs(Scy[j] - speedy) > traction * _tickRate)
                {
                    // Jacher: decouple this from tickrate
                    // this reduces bouncing when AB-ing, but at what cost?
                    // oteek: if decoupled slanted ramps make car bounce for no reason for a bit
                    Scy[j] += traction * (speedy - Scy[j]).Sign() * _tickRate;
                }
                else
                {
                    Scy[j] = speedy;
                } //

                // maxine: maybe this should be scaled to tickrate?

                if (traction < _effective.Grip)
                {
                    if (fix64.Abs(Txz - conto.Xz) > fix64.Half)
                    {
                        _dcnt++;
                    }
                    else
                    {
                        _dcnt = 0;
                    }

                    if (_dcnt > 40 * traction / _effective.Grip || BadLanding)
                    {
                        fix64 f42 = 1;

                        if (surfaceType != SurfaceType.Road)
                        {
                            f42 = (fix64)(1.2F);
                        }

                        if (random.NextFixed6401() > (fix64)0.65f)
                        {
                            conto.Dust(
                                j,
                                wheelx[j],
                                wheely[j],
                                wheelz[j],
                                (int)Scx[j],
                                (int)Scz[j],
                                f42 * Stat.Simag,
                                (int)_tilt,
                                BadLanding && Mtouch,
                                wheelGround,
                                trackSurface
                            );

                            if (!BadLanding && SkidSoundFilter.HasLateralSlip((float)Scx[j], (float)Scz[j], (float)conto.Xz))
                            {
                                SfxPlaySkid?.Invoke(this, (surfaceType, (float)fix64.Sqrt(Scx[j] * Scx[j] + Scz[j] * Scz[j])));
                                //XTPart2.Skidf(Im, i32,
                                //    (fix64) Math.Sqrt(Scx[i41] * Scx[i41] + Scz[i41] * Scz[i41]));
                            }
                        }
                    }
                    else
                    {
                        if (surfaceType == SurfaceType.OffTrack && random.NextFixed6401() > (fix64)0.8f)
                        {
                            conto.Dust(
                                j,
                                wheelx[j],
                                wheely[j],
                                wheelz[j],
                                (int)Scx[j],
                                (int)Scz[j],
                                (fix64)1.1F * Stat.Simag,
                                (int)_tilt,
                                BadLanding && Mtouch,
                                wheelGround,
                                trackSurface
                            );
                        }

                        if ((surfaceType == SurfaceType.OffRoad || surfaceType == SurfaceType.Bump)
                            && random.NextFixed6401() > (fix64)0.6f)
                        {
                            conto.Dust(
                                j,
                                wheelx[j],
                                wheely[j],
                                wheelz[j],
                                (int)Scx[j],
                                (int)Scz[j],
                                (fix64)1.15F * Stat.Simag,
                                (int)_tilt,
                                BadLanding && Mtouch,
                                wheelGround,
                                trackSurface
                            );
                        }
                    }
                }
                else if (_dcnt != 0)
                {
                    _dcnt = Math.Max(_dcnt - 2, 0);
                }

                if (surfaceType == SurfaceType.Bump || surfaceType == SurfaceType.BumpySides)
                {
                    // ds-addons: bump all 4 wheels equally

                    for (var k = 0; k < 4; k++)
                    {
                        fix64 bumpLift = surfaceType == SurfaceType.Bump ? -100 : -150;
                        fix64 rng = (fix64)0.55F;
                        Scy[k] = bumpLift * rng * Speed / Stat.Swits[2] * (Stat.Bounce - (fix64)0.3F);
                    }
                }
            }

            Txz = conto.Xz; // CHK1

            fix64 scxsum = 0;
            fix64 sczsum = 0;

            // 4 = nwheels

            for (int j = 0; j < 4; ++j)
            {
                scxsum += Scx[j];
                sczsum += Scz[j];
            }

            fix64 scxavg = scxsum * fix64.Quarter; /* nwheels */
            fix64 sczavg = sczsum * fix64.Quarter;
            fix64 scxz = fix64.Hypot(sczavg, scxavg);

            Mxz = (int)(UMath.dAtan2(-scxsum, sczsum));

            if (Skid == 2)
            {
                if (!BadLanding)
                {
                    Speed = scxz * UMath.Cos(Mxz - conto.Xz) * (revspeed ? -1 : 1);
                }

                Skid = 0;
            }

            if (BadLanding && scxsum == 0 && sczsum == 0)
            {
                surfaceType = SurfaceType.Road;
            } //

            Mtouch = false;
            Mtcount = 0;
            wasMtouch = true;
        }
        else
        {
            Skid = 2;
        }

        var nGroundedWheels = 0;
        var isWheelGrounded = new InlineArray4<bool>();
        var wheelContactNormal = new InlineArray4<f64Vector3>();
        fix64 groundY = 250 + wheelGround;
        var land = stage.StageLoader;
        bool shaped = land.Terrain.Count > 0;
        bool onSlope = false;
        fix64 wheelYThreshold = (fix64)5f;
        fix64 f48 = 0;

        for (var i49 = 0; i49 < 4; i49++)
        {
            isWheelGrounded[i49] = false;
            var groundNormal = Up;
            groundY = land.OutsideIsland(wheelx[i49], wheelz[i49])
                ? land.OffshoreY(wheelx[i49], wheelz[i49], out groundNormal)
                : shaped ? land.Terrain.SurfaceY(wheelx[i49], wheelz[i49], out groundNormal) : 250;
            groundY += wheelGround;

            bool slope = !BadLanding
                         && groundNormal.Y < (fix64)(-0.7f)
                         && (groundNormal.X != 0 || groundNormal.Z != 0);
            var drop = slope ? -(moveX * groundNormal.X + moveZ * groundNormal.Z) / groundNormal.Y : fix64.Zero;
            var follow = wasGrounded && Scy[i49] >= -5 ? fix64.Clamp(drop, 0, 30) : fix64.Zero;

            if (wheely[i49] > groundY - 5 - follow)
            {
                onSlope |= slope;
                OnGroundPlane = true;
                nGroundedWheels++;
                Wtouch = true;
                Gtouch = true;

                if (!wasMtouch && Scy[i49] != 7 * gravity * _tickRate)
                {
                    var f50 = Scy[i49] / (fix64)(333.33F);

                    if (f50 > (fix64)(0.3F))
                    {
                        f50 = (fix64)(0.3F);
                    }

                    if (surfaceType == SurfaceType.Road)
                    {
                        f50 += (fix64)1.1f;
                    }
                    else
                    {
                        f50 += (fix64)1.2f;
                    }

                    conto.Dust(
                        i49,
                        wheelx[i49],
                        groundY,
                        wheelz[i49],
                        (int)Scx[i49],
                        (int)Scz[i49],
                        f50 * Stat.Simag,
                        0,
                        BadLanding && Mtouch,
                        wheelGround,
                        trackSurface
                    );
                } // CHK2

                wheely[i49] = groundY;
                f48 += wheely[i49] - groundY;
                isWheelGrounded[i49] = true;
                wheelContactNormal[i49] = groundNormal;

                GroundScrape(conto, i49, wheelx[i49], wheely[i49], wheelz[i49], wheelGround, surfaceType);

                // Only velocity into the slope contributes to a landing impact.
                var alongSlope = drop * _oneOverTickRate;

                if (slope)
                {
                    if (wasGrounded && Scy[i49] - alongSlope < 20 && Scy[i49] >= fix64.Min(-5, alongSlope - 5))
                    {
                        Scy[i49] = alongSlope;

                        continue;
                    }

                    Scy[i49] -= alongSlope;
                }

                bounceRebound(
                    i49,
                    conto,
                    random,
                    soundPosition: new Vector3((float)wheelx[i49], (float)wheely[i49], (float)wheelz[i49])
                );
                Scy[i49] += alongSlope;
            }
        }

        // OmarTrackPieceCollision(control, conto, wheelx, wheely, wheelz, groundY, wheelYThreshold, wheelGround, ref nGroundedWheels, wasMtouch, surfaceType, out hitVertical, isWheelGrounded, random);
        PhyTrackPieceCollision(
            stage,
            control,
            conto,
            wheelx,
            wheely,
            wheelz,
            groundY,
            wheelYThreshold,
            wheelGround,
            ref nGroundedWheels,
            wasMtouch,
            surfaceType,
            out hitVertical,
            isWheelGrounded,
            wheelContactNormal,
            random,
            gravity
        );

        // sparks and scrapes

        for (var i = 0; i < 4; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                if (_crank[i, j] == _lcrank[i, j])
                {
                    _crank[i, j] = 0;
                }

                _lcrank[i, j] = _crank[i, j];
            }
        }

        if (hitVertical)
        {
            fix64 i;

            for (i = fix64.Abs(conto.Xz + 45); i > 180; i -= 360)
            {
            }

            _pmlt = fix64.Abs(i) > 90 ? 1 : -1;

            for (i = fix64.Abs(conto.Xz - 45); i > 180; i -= 360)
            {
            }

            _nmlt = fix64.Abs(i) > 90 ? 1 : -1;
        }

        conto.Xz += WheelYawStep(ref Scx, ref Scz);

        // maxine: angle assist to make hypergliding easier

        if (!control.Left && !control.Right)
        {
            var assistxz = conto.Xz;

            while (assistxz < 0)
            {
                assistxz += 360;
            }

            assistxz %= 90;

            if (assistxz > (fix64)89.5f || assistxz < fix64.Half)
            {
                conto.Xz = fix64.Round(conto.Xz / 90) * 90;
            }

            FrameTrace.AddMessage($"assistxz: {assistxz:0.00}, conto.Xz: {conto.Xz:0.00}");
        }

        // Surface orientation from plane fitting.

        var nWheelsOnSurface = 0;
        if (isWheelGrounded[0])
            nWheelsOnSurface++;
        if (isWheelGrounded[1])
            nWheelsOnSurface++;
        if (isWheelGrounded[2])
            nWheelsOnSurface++;
        if (isWheelGrounded[3])
            nWheelsOnSurface++;

        // Only invoke plane fit when at least one wheel is grounded, or when bumping (Scy is uneven)
        // Commented out because this seems to be unnecessary, the plane-fit is well behaved in the air.
        // Uncomment it if the plane-fit starts misbehaving in the air.
        // Update: Uncommented because Audi reported it still happening.
        // Update 2: Remove nWheelsOnSurface > 0 condition. This makes bouncing more predictable (more
        // like original NFM), at the cost of worse behavior on surfaces. 
        static bool Jumped(fix64 a, fix64 b)
        {
            var d = fix64.Abs(a - b);
            while (d > 180)
                d = fix64.Abs(d - 360);

            return d > 30;
        }

        if (Jumped(Pxy, _dbgPxy) || Jumped(Pzy, _dbgPzy) || Jumped(conto.Xz, _dbgXz))
            Logging.Warning(
                $"ORIENT JUMP before plane fit: Pxy {_dbgPxy:0.0}->{Pxy:0.0}, Pzy {_dbgPzy:0.0}->{Pzy:0.0}, Xz {_dbgXz:0.0}->{conto.Xz:0.0}\n{FrameTrace.GetMessageString()}"
            );
        var fitPxy = Pxy;
        var fitPzy = Pzy;

        // A collision can kick one wheel's Scy 2-4x below the others (the original does this too);
        // fitting the car's orientation to those kicked heights pitched it nose-up/down out of a
        // plain hit. With three or four wheels on a surface, fit from only the grounded wheels:
        // their heights are terrain, the airborne wheel's height is collision velocity.
        // Nose/tail/side balances have only one or two wheels grounded and the all-wheels fit is
        // what tips them over, so keep the old all-wheels fit for those.
        {
            var wheelpos = new InlineArray4<f64Vector3>();
            var used = 0;

            for (var i = 0; i < 4; i++)
            {
                if (nWheelsOnSurface >= 3 && !isWheelGrounded[i])
                    continue;
                wheelpos[used++] = new f64Vector3(wheelx[i], wheely[i] - wheelGround, wheelz[i]);
            }

            f64Vector3 terrainNormal;

            if (used == 3)
            {
                terrainNormal = f64Vector3.Cross(wheelpos[1] - wheelpos[0], wheelpos[2] - wheelpos[0]).Normalized;
            }
            else
            {
                var terrainNormal1 = f64Vector3.Cross(wheelpos[1] - wheelpos[0], wheelpos[2] - wheelpos[0]).Normalized;
                var terrainNormal2 = f64Vector3.Cross(wheelpos[3] - wheelpos[1], wheelpos[2] - wheelpos[1]).Normalized;
                terrainNormal = (terrainNormal1 + terrainNormal2).Normalized;
            }

            // Rotation order: Rx(Pxy)·Rz(Pzy)·Ry(Xz) applied to up=(0,-1,0):
            //   up = (sinP·cosXz + cosP·sinZ·sinXz,  -cosP·cosZ,  sinP·sinXz - cosP·sinZ·cosXz)
            var cosXz = UMath.Cos(conto.Xz);
            var sinXz = UMath.Sin(conto.Xz);
            var curSinP = UMath.Sin(Pxy);
            var curCosP = UMath.Cos(Pxy);
            var curSinZ = UMath.Sin(Pzy);
            var curCosZ = UMath.Cos(Pzy);
            var carUp = new f64Vector3(
                curSinP * cosXz + curCosP * curSinZ * sinXz,
                -curCosP * curCosZ,
                curSinP * sinXz - curCosP * curSinZ * cosXz
            );

            // Point the normal the same way as the car's up. Uses the full vector, not just Y,
            // which is ~0 whenever the car is on its side or vertical.
            var needsFlip = f64Vector3.Dot(terrainNormal, carUp) < fix64.Zero;
            FrameTrace.AddMessage(
                $"flipCheck: tn={terrainNormal}, carUp={carUp}, needsFlip={needsFlip}, Pxy={Pxy:0.0}, Pzy={Pzy:0.0}"
            );
            if (needsFlip)
                terrainNormal = -terrainNormal;

            var (fittedPxy, fittedPzy, gimbalLocked) = FitTerrainAngles(terrainNormal, conto.Xz, Pxy, Pzy);

            if (nWheelsOnSurface >= 3)
            {
                Pxy = fittedPxy;
                Pzy = fittedPzy;
            }
            else
            {
                // Off a surface the wheel heights are collision/bounce velocity, not terrain, and
                // snapping to them flips a car that took an uneven revlift kick onto its nose or
                // tail. Turn at most as fast as the original's per-pair rule allows: a stretched
                // pair turns 1° per original tick, a compressed one by acos(length / rest).
                var pitchStep = fix64.Max(
                    PairTurnLimit(wheelx, wheely, wheelz, 0, 2, fix64.Abs(conto.Keyz[0]) + fix64.Abs(conto.Keyz[2])),
                    PairTurnLimit(wheelx, wheely, wheelz, 1, 3, fix64.Abs(conto.Keyz[1]) + fix64.Abs(conto.Keyz[3]))
                );
                var rollStep = fix64.Max(
                    PairTurnLimit(wheelx, wheely, wheelz, 0, 1, fix64.Abs(conto.Keyx[0]) + fix64.Abs(conto.Keyx[1])),
                    PairTurnLimit(wheelx, wheely, wheelz, 2, 3, fix64.Abs(conto.Keyx[2]) + fix64.Abs(conto.Keyx[3]))
                );
                Pxy += ClampTurn(fittedPxy - Pxy, rollStep);
                Pzy += ClampTurn(fittedPzy - Pzy, pitchStep);
            }

            FrameTrace.AddMessage(
                $"terrainFit: tn={terrainNormal}, gimbalLocked={gimbalLocked}, → Pxy={Pxy:0.0}°, Pzy={Pzy:0.0}°"
            );
        }

        // Standing on the nose, the tail or a side, the wheels are stacked above each other, so one
        // falling straight down changes no angle and the fit holds the pose forever. Lean each
        // angle off its 90° balance point; exactly 90° leans towards 0.
        static fix64 TipOver(fix64 angle)
        {
            var a = angle;
            while (a > 180)
                a -= 360;
            while (a <= -180)
                a += 360;
            var lean = fix64.Abs(a) - 90; // > 0: past vertical, towards 180

            if (fix64.Abs(lean) >= 30)
                return angle;
            var away = lean > fix64.Zero ? fix64.One : -fix64.One;

            return angle + (a >= fix64.Zero ? away : -away) * 9 * _tickRate;
        }

        static fix64 PairTurnLimit(
            in InlineArray4<fix64> x,
            in InlineArray4<fix64> y,
            in InlineArray4<fix64> z,
            int a,
            int b,
            fix64 rest
        )
        {
            if (rest <= fix64.Zero)
                return 180;
            var ratio = UMath.Hypot3(x[a] - x[b], y[a] - y[b], z[a] - z[b]) / rest;

            return ratio >= (fix64)0.9998f ? _tickRate : UMath.dAcos(ratio);
        }

        static fix64 ClampTurn(fix64 delta, fix64 limit)
        {
            while (delta > 180)
                delta -= 360;
            while (delta <= -180)
                delta += 360;

            return fix64.Clamp(delta, -limit, limit);
        }

        if (nWheelsOnSurface > 0)
        {
            Pzy = TipOver(Pzy);
            Pxy = TipOver(Pxy);
            FrameTrace.AddMessage($"tipOver: → Pxy={Pxy:0.0}°, Pzy={Pzy:0.0}°");
        }

        if (Jumped(Pxy, fitPxy) || Jumped(Pzy, fitPzy))
            Logging.Warning(
                $"ORIENT JUMP in plane fit: Pxy {fitPxy:0.0}->{Pxy:0.0}, Pzy {fitPzy:0.0}->{Pzy:0.0}\n{FrameTrace.GetMessageString()}"
            );
        _dbgPxy = Pxy;
        _dbgPzy = Pzy;
        _dbgXz = conto.Xz;

        if (onSlope && nGroundedWheels == 4)
            Mtouch = true;
        else if (nGroundedWheels == 4)
        {
            int i_86 = 0;

            while (Pzy < 360)
            {
                Pzy += 360;
                conto.Zy += 360;
            }

            while (Pzy > 360)
            {
                Pzy -= 360;
                conto.Zy -= 360;
            }

            if (Pzy < 190 && Pzy > 170)
            {
                Pzy = 180;
                conto.Zy = 180;
                i_86++;
            }

            if (Pzy > 350 || Pzy < 10)
            {
                Pzy = 0;
                conto.Zy = 0;
                i_86++;
            }

            while (Pxy < 360)
            {
                Pxy += 360;
                conto.Xy += 360;
            }

            while (Pxy > 360)
            {
                Pxy -= 360;
                conto.Xy -= 360;
            }

            if (Pxy < 190 && Pxy > 170)
            {
                Pxy = 180;
                conto.Xy = 180;
                i_86++;
            }

            if (Pxy > 350 || Pxy < 10)
            {
                Pxy = 0;
                conto.Xy = 0;
                i_86++;
            }

            if (i_86 == 2)
            {
                Mtouch = true; //DS-addons: Bad landing hotfix
            }
        }

        if (!Mtouch && Wtouch)
        {
            // 10 original frames.

            if (_cntouch >= 10 * Physics.OriginalTicksPerNewTick)
            {
                Mtouch = true; //DS-addons: Bad landing hotfix
            }
            else
            {
                _cntouch++;
            }
        }
        else
            _cntouch = 0; // CHK12
        //DS-addons: Bad landing hotfix

        fix64 newy = ((wheely[0] + wheely[1] + wheely[2] + wheely[3]) * fix64.Quarter
                      - bottomy * UMath.Cos(Pzy) * UMath.Cos(Pxy)
                      + airy);
        py = conto.Y - newy;
        conto.Y = newy;
        //conto.y = (int) ((fs_23[0] + fs_23[1] + fs_23[2] + fs_23[3]) * fix64.Quarter - (fix64) i_10 * Cos(this.Pzy) * Cos(this.Pxy) + f_12);
        //
        if (zyinv)
            xneg = -1;
        else
            xneg = 1;

        FrameTrace.AddMessage($"airx: {airx:0.00}, airz: {airz:0.00}, sum: {UMath.Sin(Pxy):0.00}, sum2: {UMath.Sin(Pzy):0.00}");

        // CHK13
        // car sliding fix by jacher: do not adjust to tickrate
        conto.X = ((wheelx[0]
                    - conto.Keyx[0] * UMath.Cos(conto.Xz)
                    + xneg * conto.Keyz[0] * UMath.Sin(conto.Xz)
                    + wheelx[1]
                    - conto.Keyx[1] * UMath.Cos(conto.Xz)
                    + xneg * conto.Keyz[1] * UMath.Sin(conto.Xz)
                    + wheelx[2]
                    - conto.Keyx[2] * UMath.Cos(conto.Xz)
                    + xneg * conto.Keyz[2] * UMath.Sin(conto.Xz)
                    + wheelx[3]
                    - conto.Keyx[3] * UMath.Cos(conto.Xz)
                    + xneg * conto.Keyz[3] * UMath.Sin(conto.Xz))
                   * fix64.Quarter
                   + bottomy * UMath.Sin(Pxy) * UMath.Cos(conto.Xz)
                   - bottomy * UMath.Sin(Pzy) * UMath.Sin(conto.Xz)
                   + airx);

        conto.Z = ((wheelz[0]
                    - xneg * conto.Keyz[0] * UMath.Cos(conto.Xz)
                    - conto.Keyx[0] * UMath.Sin(conto.Xz)
                    + wheelz[1]
                    - xneg * conto.Keyz[1] * UMath.Cos(conto.Xz)
                    - conto.Keyx[1] * UMath.Sin(conto.Xz)
                    + wheelz[2]
                    - xneg * conto.Keyz[2] * UMath.Cos(conto.Xz)
                    - conto.Keyx[2] * UMath.Sin(conto.Xz)
                    + wheelz[3]
                    - xneg * conto.Keyz[3] * UMath.Cos(conto.Xz)
                    - conto.Keyx[3] * UMath.Sin(conto.Xz))
                   * fix64.Quarter
                   + bottomy * UMath.Sin(Pxy) * UMath.Sin(conto.Xz)
                   - bottomy * UMath.Sin(Pzy) * UMath.Cos(conto.Xz)
                   + airz);

        if (fix64.Abs(Speed) > 10 || !Mtouch)
        {
            // if (fix64.Abs(Pxy - conto.Xy) >= 4)
            // {
            //     if (Pxy > conto.Xy)
            //     {
            //         conto.Xy += (2 + (Pxy - conto.Xy) * fix64.Half);
            //     }
            //     else
            //     {
            //         conto.Xy -= (2 + (conto.Xy - Pxy) * fix64.Half);
            //     }
            // }
            // else
            {
                conto.Xy = Pxy;
            }
            // if (fix64.Abs(Pzy - conto.Zy) >= 4)
            // {
            //     if (Pzy > conto.Zy)
            //     {
            //         conto.Zy += (2 + (Pzy - conto.Zy) * fix64.Half);
            //     }
            //     else
            //     {
            //         conto.Zy -= (2 + (conto.Zy - Pzy) * fix64.Half);
            //     }
            // }
            // else
            {
                conto.Zy = Pzy;
            }
            FrameTrace.AddMessage(
                $"AFT xy: {conto.Xy:0.00}, pxy: {Pxy:0.00}, zy: {conto.Zy:0.00}, pzy: {Pzy:0.00}, xz: {conto.Xz:0.00}"
            );
        } // CHK14

        if (Wtouch && !BadLanding)
        {
            var f87 = (Speed / (fix64)Stat.Swits[2] * 14 * (Stat.Bounce - (fix64)0.4f));

            if (control.Left && _tilt < f87 && _tilt >= 0)
            {
                _tilt += (fix64)0.4f * _tickRate;
            }
            else if (control.Right && _tilt > -f87 && _tilt <= 0)
            {
                _tilt -= (fix64)0.4f * _tickRate;
            }
            else if (fix64.Abs(_tilt) > 3 * (Stat.Bounce - (fix64)0.4f))
            {
                if (_tilt > 0)
                {
                    _tilt -= 3 * (Stat.Bounce - (fix64)0.3f) * _tickRate;
                }
                else
                {
                    _tilt += 3 * (Stat.Bounce - (fix64)0.3f) * _tickRate;
                }
            }
            else
            {
                _tilt = 0;
            }

            conto.Xy += _tilt * _tickRate;
            FrameTrace.AddMessage($"y before tilt: {conto.Y}");

            if (Gtouch)
            {
                conto.Y -= (int)((_tilt / (fix64)1.5f) * _tickRate);
            }

            FrameTrace.AddMessage($"y after tilt: {conto.Y}");
            FrameTrace.AddMessage($"tilt: {_tilt}");
        }
        else if (_tilt != 0)
        {
            _tilt = 0;
        }

        if (Wtouch && surfaceType == SurfaceType.OffRoad)
        {
            conto.Zy += (int)((random.NextFixed6401() * 6 * Speed / Stat.Swits[2] - 3 * Speed / Stat.Swits[2])
                              * (Stat.Bounce - (fix64)0.3f));
            conto.Xy += (int)((random.NextFixed6401() * 6 * Speed / Stat.Swits[2] - 3 * Speed / Stat.Swits[2])
                              * (Stat.Bounce - (fix64)0.3f));
        }

        if (Wtouch && surfaceType == SurfaceType.OffTrack)
        {
            conto.Zy += (int)((random.NextFixed6401() * 4 * Speed / Stat.Swits[2] - 2 * Speed / Stat.Swits[2])
                              * (Stat.Bounce - (fix64)0.3f));
            conto.Xy += (int)((random.NextFixed6401() * 4 * Speed / Stat.Swits[2] - 2 * Speed / Stat.Swits[2])
                              * (Stat.Bounce - (fix64)0.3f));
        } // CHK15

        if (!Wasted)
        {
            var submerged = car.IsDrowningSubmerged(land);
            var grace = land.WaterGraceSeconds ?? StageLoader.DefaultWaterGraceSeconds;
            var graceTicks = Math.Max(0, (int)MathF.Ceiling(grace * Physics.TargetTps));

            if (submerged)
            {
                if (_waterSubmergedTicks == 0)
                    _waterEntryDamage = _waterDamage;
                _waterSubmergedTicks++;
                _waterHealAccumulator = 0;

                if (graceTicks == 0)
                {
                    _waterDamage = Stat.Maxmag;
                    DamagePoints = Stat.Maxmag;
                    Cntdest = 7;
                    Drowned = true;
                }
                else
                {
                    var progress = Math.Min(_waterSubmergedTicks, graceTicks);
                    var remaining = Math.Max(0, Stat.Maxmag - _waterEntryDamage);
                    _waterDamage = _waterEntryDamage + (int)((long)remaining * progress / graceTicks);

                    if (_waterSubmergedTicks >= graceTicks)
                    {
                        _waterDamage = Stat.Maxmag;
                        DamagePoints = Stat.Maxmag;
                        Cntdest = 7;
                        Drowned = true;
                    }
                }
            }
            else
            {
                _waterSubmergedTicks = 0;

                if (_waterDamage > 0)
                {
                    var recoverTicks = Math.Max(1, graceTicks);
                    _waterHealAccumulator += Stat.Maxmag;
                    var heal = _waterHealAccumulator / recoverTicks;
                    _waterHealAccumulator %= recoverTicks;
                    _waterDamage = Math.Max(0, _waterDamage - heal);
                    if (_waterDamage == 0)
                        _waterHealAccumulator = 0;
                }
            }
        }

        if (IsInvulnerable && !Drowned)
        {
            DamagePoints = 0;
            Cntdest = 0;
        }

        if (DamagePoints >= Stat.Maxmag && !Wasted)
        {
            Distruct?.Invoke(this, EventArgs.Empty);

            if (Cntdest == 7)
            {
                Wasted = true;
            }
            else
            {
                Cntdest++;
            }

            if (Cntdest == 1)
            {
                //Record.Dest[Im] = 300;
            }
        }

        /*for (var i92 = 0; i92 < CheckPoints.N; i92++)
        {
            if (CheckPoints.Typ[i92] > 0)
            {
                i91++;
                if (CheckPoints.Typ[i92] == 1)
                {
                    if (Clear == i91 + Nlaps * CheckPoints.Nsp)
                    {
                        i4 = 1;
                    }
                    if (fix64.Abs(conto.Z - CheckPoints.Z[i92]) <
                        60 + fix64.Abs(Scz[0] + Scz[1] + Scz[2] + Scz[3]) / 4 &&
                        fix64.Abs(conto.X - CheckPoints.X[i92]) < 700 &&
                        fix64.Abs(conto.Y - CheckPoints.Y[i92] + 350) < 450 &&
                        Clear == i91 + Nlaps * CheckPoints.Nsp - 1)
                    {
                        Clear = i91 + Nlaps * CheckPoints.Nsp;
                        Pcleared = i92;
                        _focus = -1;
                    }
                }
                if (CheckPoints.Typ[i92] == 2)
                {
                    if (Clear == i91 + Nlaps * CheckPoints.Nsp)
                    {
                        i4 = 1;
                    }
                    if (fix64.Abs(conto.X - CheckPoints.X[i92]) <
                        60 + fix64.Abs(Scx[0] + Scx[1] + Scx[2] + Scx[3]) / 4 &&
                        fix64.Abs(conto.Z - CheckPoints.Z[i92]) < 700 &&
                        fix64.Abs(conto.Y - CheckPoints.Y[i92] + 350) < 450 &&
                        Clear == i91 + Nlaps * CheckPoints.Nsp - 1)
                    {
                        Clear = i91 + Nlaps * CheckPoints.Nsp;
                        Pcleared = i92;
                        _focus = -1;
                    }
                }
            }
            if (Py(conto.X / 100, CheckPoints.X[i92] / 100, conto.Z / 100, CheckPoints.Z[i92] / 100) * i4 < i90 ||
                i90 == 0)
            {
                i89 = i92;
                i90 = Py(conto.X / 100, CheckPoints.X[i92] / 100, conto.Z / 100, CheckPoints.Z[i92] / 100) * i4;
            }
        }
        if (Clear == i91 + Nlaps * CheckPoints.Nsp)
        {
            Nlaps++;
            if (XTGraphics.Multion == 1 && Im == XTGraphics.Im)
            {
                if (XTGraphics.Laptime < XTGraphics.Fastestlap || XTGraphics.Fastestlap == 0)
                {
                    XTGraphics.Fastestlap = XTGraphics.Laptime;
                }
                XTGraphics.Laptime = 0;
            }
        }
        if (Im == XTGraphics.Im)
        {
            if (XTGraphics.Multion == 1 && XTGraphics.Starcnt == 0)
            {
                XTGraphics.Laptime++;
            }
            for (Medium.Checkpoint = Clear;
                 Medium.Checkpoint >= CheckPoints.Nsp;
                 Medium.Checkpoint -= CheckPoints.Nsp)
            {
            }
            if (Clear == CheckPoints.Nlaps * CheckPoints.Nsp - 1)
            {
                Medium.Lastcheck = true;
            }
            if (CheckPoints.Haltall)
            {
                Medium.Lastcheck = false;
            }
        }
        if (_focus == -1)
        {
            if (Im == XTGraphics.Im)
            {
                i89 += 2;
            }
            else
            {
                i89++;
            }
            if (!Nofocus)
            {
                i91 = Pcleared + 1;
                if (i91 >= CheckPoints.N)
                {
                    i91 = 0;
                }
                while (CheckPoints.Typ[i91] <= 0)
                {
                    if (++i91 >= CheckPoints.N)
                    {
                        i91 = 0;
                    }
                }

                if (i89 > i91 && (Clear != Nlaps * CheckPoints.Nsp || i89 < Pcleared))
                {
                    i89 = i91;
                    _focus = i89;
                }
            }
            if (i89 >= CheckPoints.N)
            {
                i89 -= CheckPoints.N;
            }
            if (CheckPoints.Typ[i89] == -3)
            {
                i89 = 0;
            }
            if (Im == XTGraphics.Im)
            {
                if (Missedcp != -1)
                {
                    Missedcp = -1;
                }
            }
            else if (Missedcp != 0)
            {
                Missedcp = 0;
            }
        }
        else
        {
            i89 = _focus;
            if (Im == XTGraphics.Im)
            {
                if (Missedcp == 0 && Mtouch && Math.Sqrt(Py(conto.X / 10, CheckPoints.X[_focus] / 10, conto.Z / 10,
                        CheckPoints.Z[_focus] / 10)) > 800.0F)
                {
                    Missedcp = 1;
                }
                if (Missedcp == -2 && Math.Sqrt(Py(conto.X / 10, CheckPoints.X[_focus] / 10, conto.Z / 10,
                        CheckPoints.Z[_focus] / 10)) < 400.0F)
                {
                    Missedcp = 0;
                }
                if (Missedcp != 0 && Mtouch && Math.Sqrt(Py(conto.X / 10, CheckPoints.X[_focus] / 10, conto.Z / 10,
                        CheckPoints.Z[_focus] / 10)) < 250.0F)
                {
                    Missedcp = 68;
                }
            }
            else
            {
                Missedcp = 1;
            }
            if (Nofocus)
            {
                _focus = -1;
                Missedcp = 0;
            }
        }
        if (Nofocus)
        {
            Nofocus = false;
        }
        Point = i89;
        if (_fixes != 0)
        {
            if (Medium.Noelec == 0)
            {
                for (var i93 = 0; i93 < CheckPoints.Fn; i93++)
                {
                    if (!CheckPoints.Roted[i93])
                    {
                        if (fix64.Abs(conto.Z - CheckPoints.Fz[i93]) < 200 && Py(conto.X / 100,
                                CheckPoints.Fx[i93] / 100, conto.Y / 100, CheckPoints.Fy[i93] / 100) < 30)
                        {
                            if (conto.Dist == 0)
                            {
                                conto.Fcnt = 8;
                            }
                            else
                            {
                                if (Im == XTGraphics.Im && !conto.Fix && !XTGraphics.Mutes)
                                {
                                    XTGraphics.Carfixed.Play();
                                }
                                conto.Fix = true;
                            }
                            Record.Fix[Im] = 300;
                        }
                    }
                    else if (fix64.Abs(conto.X - CheckPoints.Fx[i93]) < 200 && Py(conto.Z / 100,
                                 CheckPoints.Fz[i93] / 100, conto.Y / 100, CheckPoints.Fy[i93] / 100) < 30)
                    {
                        if (conto.Dist == 0)
                        {
                            conto.Fcnt = 8;
                        }
                        else
                        {
                            if (Im == XTGraphics.Im && !conto.Fix && !XTGraphics.Mutes)
                            {
                                XTGraphics.Carfixed.Play();
                            }
                            conto.Fix = true;
                        }
                        Record.Fix[Im] = 300;
                    }
                }
            }
        }
        else
        {
            for (var i94 = 0; i94 < CheckPoints.Fn; i94++)
            {
                if (Rpy(conto.X / 100, CheckPoints.Fx[i94] / 100, conto.Y / 100, CheckPoints.Fy[i94] / 100,
                        conto.Z / 100, CheckPoints.Fz[i94] / 100) < 760)
                {
                    Medium.Noelec = 2;
                }
            }
        }*/ // CHK16

        if (Newedcar != 0)
        {
            Newedcar--;

            if (Newedcar == 10)
            {
                Newcar = false;
            }
        }

        if (!Mtouch)
        {
            if (TabletopCounter != 1)
            {
                TabletopCounter = 1;
                _lxz = conto.Xz;
            }

            if (StuntState == 2 || StuntState == -1)
            {
                TotalStuntXy += ((RightComponent - LeftComponent) * _tickRate);

                if (fix64.Abs(TotalStuntXy) > 135 || fix64.Abs(TotalStuntXy - _tabletopXyOrigin) > 135)
                {
                    RightTabletop = true;
                }

                TotalStuntZy += ((UpComponent - DownComponent) * _tickRate);

                if (TotalStuntZy > 135 || TotalStuntZy - _tabletopZyOrigin > 135)
                {
                    ForwardTabletop = true;
                }

                if (TotalStuntZy < -135 || TotalStuntZy - _tabletopZyOrigin < -135)
                {
                    BackwardsTabletop = true;
                }
            }

            if (_lxz != conto.Xz)
            {
                TotalStuntXz += (_lxz - conto.Xz) * _tickRate;
                _lxz = conto.Xz;
            }

            if (_surfCount < (10 * (_oneOverTickRate)))
            {
                if (control.Wall != -1)
                {
                    Surfing = true;
                }

                _surfCount++;
            }
        }
        else if (!Wasted)
        {
            if (!BadLanding)
            {
                if (CapsizedCounter != 0)
                {
                    CapsizedCounter = 0;
                }

                if (Gtouch && TabletopCounter != 0)
                {
                    if (TabletopCounter == 9)
                    {
                        bool JustSurfer = true;
                        Powerup = 0;

                        if (fix64.Abs(TotalStuntXy) > 90)
                        {
                            JustSurfer = false;
                            Powerup += fix64.Abs(TotalStuntXy) / 24;
                        }
                        else if (RightTabletop)
                        {
                            JustSurfer = false;
                            Powerup += 30;
                        }

                        if (fix64.Abs(TotalStuntZy) > 90)
                        {
                            JustSurfer = false;
                            Powerup += fix64.Abs(TotalStuntZy) / 18;
                        }
                        else
                        {
                            if (ForwardTabletop)
                            {
                                JustSurfer = false;
                                Powerup += 40;
                            }

                            if (BackwardsTabletop)
                            {
                                JustSurfer = false;
                                Powerup += 40;
                            }
                        }

                        if (fix64.Abs(TotalStuntXz) > 90)
                        {
                            JustSurfer = false;
                            Powerup += fix64.Abs(TotalStuntXz) / 18;
                        }

                        if (Surfing)
                        {
                            Powerup += 30;
                        }

                        Power += Powerup;

                        // dont invoke powerup if we only did a surf...
                        if (!JustSurfer)
                            PowerUp?.Invoke(this, (float)Powerup);

                        /*if (Im == XTGraphics.Im && (int) Powerup > Record.Powered && Record.Wasted == 0 &&
                            (Powerup > 60 || CheckPoints.Stage == 1 || CheckPoints.Stage == 2))
                        {
                            _rpdcatch = 30;
                            if (Record.Hcaught)
                            {
                                Record.Powered = (int) Powerup;
                            }
                            if (XTGraphics.Multion == 1 && Powerup > XTGraphics.Beststunt)
                            {
                                XTGraphics.Beststunt = (int) Powerup;
                            }
                        }*/

                        if (Power > 98)
                        {
                            Power = 98;

                            if (Powerup > 150)
                            {
                                _xtpower = (int)(200 * _oneOverTickRate);
                            }
                            else
                            {
                                _xtpower = (int)(100 * _oneOverTickRate);
                            }
                        }

                        if (!UsesRemoteStuntFeedback)
                            LatestStunt = CompletedStunt.Capture(this, LatestStunt.Sequence + 1);
                    } // CHK17

                    if (TabletopCounter == 10)
                    {
                        TotalStuntXy = 0;
                        TotalStuntZy = 0;
                        TotalStuntXz = 0;
                        _tabletopXyOrigin = 0;
                        _tabletopZyOrigin = 0;
                        ForwardTabletop = false;
                        RightTabletop = false;
                        BackwardsTabletop = false;
                        TabletopCounter = 0;
                        _surfCount = 0;
                        Surfing = false;
                    }
                    else
                    {
                        TabletopCounter++;
                    }
                }
            }
            else
            {
                if (TabletopCounter != 0)
                {
                    TotalStuntXy = 0;
                    TotalStuntZy = 0;
                    TotalStuntXz = 0;
                    _tabletopXyOrigin = 0;
                    _tabletopZyOrigin = 0;
                    ForwardTabletop = false;
                    RightTabletop = false;
                    BackwardsTabletop = false;
                    TabletopCounter = 0;
                    _surfCount = 0;
                    Surfing = false;
                }

                if (CapsizedCounter == 0)
                {
                    var i95 = 0;

                    for (var i96 = 0; i96 < 4; i96++)
                    {
                        if (fix64.Abs(Scz[i96]) < 70 && fix64.Abs(Scx[i96]) < 70)
                        {
                            i95++;
                        }
                    }

                    if (i95 == 4)
                    {
                        CapsizedCounter = 1;
                    }
                }
                else
                {
                    CapsizedCounter++;

                    if (CapsizedCounter == 30)
                    {
                        Speed = 0;
                        conto.Y += Stat.Flipy;
                        Pxy += 180;
                        conto.Xy += 180;
                        CapsizedCounter = 0;
                    }
                }
            }

            if (TabletopCounter == 0 && Speed != 0)
            {
                if (_xtpower == 0)
                {
                    if (Power > 0)
                    {
                        Power -= (Power * Power * Power / Stat.Powerloss * (fix64)stage.Physics.Powerloss) * _tickRate;
                    }
                    else
                    {
                        Power = 0;
                    }
                }
                else
                {
                    _xtpower--;
                }
            }
        } // CHK18

        // lava(): burn a share of max health while grounded. phy-addons applies this per
        // original-rate tick (21.4 Hz), so scale it to this submission's tick rate.

        if (stage.Physics.Lava > 0 && Mtouch && !Wasted && DamagePoints < Stat.Maxmag && conto.Y + conto.Grat >= -250)
        {
            DamagePoints += (int)((fix64)stage.Physics.Lava / 100 * Stat.Maxmag / (fix64)21.276596F * _tickRate);
        }

        // deathzone(): stage-authored hazard cylinders. Each zone lands its damage on every
        // IntervalTicks-th simulation tick while the car is inside it.

        _deathZoneTick++;

        if (!Wasted && DamagePoints < Stat.Maxmag && stage.StageLoader.DeathZones.Count > 0)
        {
            foreach (var zone in stage.StageLoader.DeathZones)
            {
                if (zone.Damage <= 0 || zone.Radius <= 0)
                    continue;

                var dx = conto.X - zone.X;
                var dz = conto.Z - zone.Z;

                if (dx * dx + dz * dz > (fix64)zone.Radius * zone.Radius)
                    continue;
                if (conto.Y > zone.Y + 200 || conto.Y < zone.Y - zone.Height)
                    continue;
                if (_deathZoneTick % Math.Max(zone.IntervalTicks, 1) != 0)
                    continue;

                DamagePoints = zone.Damage >= Stat.Maxmag - DamagePoints
                    ? Stat.Maxmag
                    : DamagePoints + zone.Damage;

                if (DamagePoints >= Stat.Maxmag)
                    break;
            }
        }

        // Converging walls: phy damages a car outside the shrinking stage rectangle by
        // maxmag/800 per original tick, scaled by the stage's track-damage multiplier.

        if (stage.Walls.Closing
            && !Wasted
            && DamagePoints < Stat.Maxmag
            && !stage.Walls.IsInBounds(conto.X, conto.Z))
        {
            DamagePoints += (int)((fix64)Stat.Maxmag / 800 * _tickRate * (fix64)stage.Physics.Damage);
        }

        // Wall touch is a per-tick flag: it feeds `Surfing` above, so every car must
        // clear it or one wall hit leaves it surfing (and earning power) forever.

        if (control.Wall != -1)
        {
            control.Wall = -1;
        }

        if (Im != 0 && Lastcolido != 0 && !Wasted)
        {
            Lastcolido--;
        }

        /*if (Dest)
        {
            if (CheckPoints.Dested[Im] == 0)
            {
                if (Lastcolido == 0)
                {
                    CheckPoints.Dested[Im] = 1;
                }
                else
                {
                    CheckPoints.Dested[Im] = 2;
                }
            }
        }
        else if (CheckPoints.Dested[Im] != 0 && CheckPoints.Dested[Im] != 3)
        {
            CheckPoints.Dested[Im] = 0;
        }
        if (Im == XTGraphics.Im && Record.Wasted == 0 && _rpdcatch != 0)
        {
            _rpdcatch--;
            if (_rpdcatch == 0)
            {
                Record.Cotchinow(Im);
                if (Record.Hcaught)
                {
                    Record.Whenwasted = (int) (185 + RandomSFloat() * 20);
                }
            }
        }*/

        // Contact as resolved this tick, so a gamemode reads the outcome rather than a stale flag.
        Grounded = Mtouch || Wtouch || Gtouch || OnGroundPlane;
        PostStep?.Invoke(this);
    }


    private void GroundScrape(ContO conto, int wheel, fix64 x, fix64 y, fix64 z, fix64 wheelGround, SurfaceType surface)
    {
        if (!BadLanding || surface is not (SurfaceType.Road or SurfaceType.OffTrack))
            return;
        if (Scx[wheel] * Scx[wheel] + Scz[wheel] * Scz[wheel] < 3600)
            return;

        IsGroundScraping = true;
        conto.Spark(x, y, z, Scx[wheel], Scy[wheel], Scz[wheel], 1, (int)wheelGround);
        SfxPlayGscrape?.Invoke(this, ((int)Scx[wheel], (int)Scy[wheel], (int)Scz[wheel]));
    }

    // input: number of grounded wheels to medium
    // output: hitVertical when colliding against a wall
    private void PhyTrackPieceCollision(
        BackendStage stage,
        Control control,
        ContO conto,
        Span<fix64> wheelx,
        Span<fix64> wheely,
        Span<fix64> wheelz,
        fix64 groundY,
        fix64 wheelYThreshold,
        fix64 wheelGround,
        ref int nGroundedWheels,
        bool wasMtouch,
        SurfaceType surfaceType,
        out bool hitVertical,
        Span<bool> isWheelGrounded,
        Span<f64Vector3> wheelContactNormal,
        DeterministicRandom random,
        fix64 gravity
    )
    {
        hitVertical = false;
        _stageImpacts.Clear();
        _stageCollisionTick++;

        var isWheelTouchingPiece = new InlineArray4<bool>(); // nwheels
        var wheelBoosts = new InlineArray4<f64Vector3>();

        int touching = 0; //Phy-addons: Fix sliding on floating pieces
        int nWheelsRoadRamp = 0;
        int nWheelsDirtRamp = 0;
        int nWheelsOverRamp = 0;

        for (int k = 0; k < 4; k++)
        {
            var position = new f64Vector3(wheelx[k], wheely[k] - wheelGround, wheelz[k]);
            var velocity = new f64Vector3(Scx[k], Scy[k], Scz[k]);

            if (!isWheelTouchingPiece[k])
            {
                FrameTrace.AddMessage("start wheel");
                var collidables = stage.RetrievePointCollidables(wheelx[k], wheelz[k]);
                var loader = stage.StageLoader;
                bool raisedRoad = loader.OutsideIsland(wheelx[k], wheelz[k])
                                  || loader.Terrain.Count > 0 && loader.Terrain.SurfaceYWithoutNormal(wheelx[k], wheelz[k]) > 250;
                var (supportIndex, boostDirection) = FindBoxContacts(collidables, position, velocity, raisedRoad);
                var supportOwner = supportIndex >= 0 ? collidables[supportIndex].Owner : null;
                var hitBoxSupport = false;
                var hitBoxWall = false;
                var countedRamp = false;

                for (var candidate = 0; candidate < collidables.Length; candidate++)
                {
                    var collidable = collidables[candidate];

                    if (collidable.Owner is { IsDestroyed: true })
                        continue;

                    if (hitBoxWall && candidate != supportIndex)
                        continue;
                    if (hitBoxSupport
                        && (ReferenceEquals(collidable.Owner, supportOwner)
                            || !collidable.TryGetValue(out ShapeWall _)))
                        continue;

                    if (collidable.TryGetValue(out ShapeMesh boxMesh))
                    {
                        var collisionMesh = boxMesh.CollisionMesh;

                        // Transform wheel into object-local space (1 transform per mesh, not 3 per triangle)
                        var localPosition = (position - boxMesh.GameObjectPosition).RotateXz(-boxMesh.GameObjectXz);
                        var localVelocity = velocity.RotateXz(-boxMesh.GameObjectXz);

                        for (var i = 0; i < collisionMesh.Indices.Length; i += 3)
                        {
                            // Vertices are already in object-local space — no transform needed
                            var p0 = collisionMesh.Vertices[collisionMesh.Indices[i]];
                            var p1 = collisionMesh.Vertices[collisionMesh.Indices[i + 1]];
                            var p2 = collisionMesh.Vertices[collisionMesh.Indices[i + 2]];

                            if (!TriangleMesh.PointInTriangleAABB(collisionMesh.Aabb[i / 3], localPosition))
                                continue;

                            var edge1 = p1 - p0;
                            var edge2 = p2 - p0;
                            var normal = f64Vector3.Cross(edge1, edge2);
                            // Compute length via float to avoid fix64 overflow on large triangles
                            var floatLength = normal.LengthNoOverflow();

                            if (floatLength < (fix64)1e-3f)
                                continue; // degenerate triangle
                            var normalizedNormal = new f64Vector3(
                                normal.X / floatLength,
                                normal.Y / floatLength,
                                normal.Z / floatLength
                            );
                            var groundness = -normal.Y / floatLength;
                            var toPoint = localPosition - p0;
                            var triangleData = new TriangleMesh.TriangleData(edge1, edge2, normalizedNormal, groundness, toPoint);

                            if (k == 0)
                            {
                                // Find closest triangle center to wheel in XZ (local space)
                                var center = (p0 + p1 + p2) / (fix64)3;
                                var dxz = fix64.Sqrt(
                                    (center.X - localPosition.X) * (center.X - localPosition.X)
                                    + (center.Z - localPosition.Z) * (center.Z - localPosition.Z)
                                );

                                if ((float)dxz < 500 && groundness > (fix64)0.3f)
                                {
                                    var inTri = TriangleMesh.DebugPointInTriangle(edge1, edge2, toPoint);
                                    var surfaceY = fix64.Abs(normalizedNormal.Y) > (fix64)1e-6
                                        ? p0.Y
                                          - (normalizedNormal.X * (localPosition.X - p0.X)
                                             + normalizedNormal.Z * (localPosition.Z - p0.Z))
                                          / normalizedNormal.Y
                                        : 999;
                                    FrameTrace.AddMessage(
                                        $"TRI[{i / 3}] p0=({(float)p0.X:F0},{(float)p0.Y:F0},{(float)p0.Z:F0}) inTri={inTri} surfY={(float)surfaceY:F0} localWheel=({(float)localPosition.X:F0},{(float)localPosition.Y:F0},{(float)localPosition.Z:F0})"
                                    );
                                }
                            }

                            // Ground/ramp triangle: snap wheel Y to surface (local space, then convert back)

                            if (triangleData.IsGround)
                            {
                                if (TriangleMesh.ResolveGround(p0, p1, p2, localPosition, triangleData) is { } groundHit)
                                {
                                    FrameTrace.AddMessage(
                                        triangleData.IsGround
                                            ? $"ground triangle (normal {(float)normalizedNormal.X:F2}, {(float)normalizedNormal.Y:F2}, {(float)normalizedNormal.Z:F2}, groundness {(float)groundness:F2})"
                                            : $"wall triangle (normal {(float)normalizedNormal.X:F2}, {(float)normalizedNormal.Y:F2}, {(float)normalizedNormal.Z:F2})"
                                    );

                                    touching |= 1 << k;
                                    ++nGroundedWheels;

                                    isWheelGrounded[k] = true;
                                    // normalizedNormal is in object-local XZ space; RotateXz brings it to world space.
                                    // groundness > 0 ⟹ normalizedNormal.Y < 0, which is the -Y (up) direction in Y-down. ✓
                                    wheelContactNormal[k] = normalizedNormal.RotateXz(boxMesh.GameObjectXz);
                                    RecordStageSurfaceImpact(collidable, velocity, wheelContactNormal[k]);

                                    Wtouch = true;
                                    Gtouch = true;

                                    // Lift: reduce downward velocity proportional to ramp penetration depth
                                    // Matches BoxRamp's Scy[k] -= zTmp / liftDivider logic
                                    var zTmp = localPosition.Y - groundHit.newY;
                                    // if (zTmp > 0 && zTmp < 200)
                                    {
                                        var rampAngleDeg = fix64.Acos(fix64.Clamp(triangleData.Groundness, -1, 1))
                                                           * fix64.RadToDeg;
                                        var liftDivider = 1 + (50 - fix64.Abs(rampAngleDeg)) / (fix64)30;
                                        if (liftDivider < 4)
                                            liftDivider = 4;
                                        FrameTrace.AddMessage(
                                            $"ramp lift: {zTmp} liftDivider: {liftDivider:F2} total: {zTmp / liftDivider:F2}"
                                        );
                                        Scy[k] -= zTmp / liftDivider;
                                    }

                                    // newY is in local space; RotateXz doesn't affect Y, so just add object Y
                                    wheely[k] = groundHit.newY + boxMesh.GameObjectPosition.Y + wheelGround;

                                    if (!wasMtouch && Scy[k] != 7 * gravity * _tickRate)
                                    {
                                        fix64 dustMag = Scy[k] / (fix64)(333.33F);
                                        if (dustMag > (fix64)(0.3F))
                                            dustMag = (fix64)(0.3F);
                                        if (surfaceType == SurfaceType.Road)
                                            dustMag += (fix64)1.1f;
                                        else
                                            dustMag += (fix64)1.2f;
                                        conto.Dust(
                                            k,
                                            wheelx[k],
                                            wheely[k],
                                            wheelz[k],
                                            (int)Scx[k],
                                            (int)Scz[k],
                                            dustMag * Stat.Simag,
                                            0,
                                            BadLanding && Mtouch,
                                            (int)wheelGround,
                                            collidable.SurfaceType
                                        );
                                    }

                                    GroundScrape(conto, k, wheelx[k], wheely[k], wheelz[k], wheelGround, collidable.SurfaceType);
                                    // TODO: this makes going up mesh ramps janky. but we ideally want to allow bouncing on mesh collisions, so we need a better solution 
                                    // bounceRebound(k, conto, random);
                                    isWheelTouchingPiece[k] = true;
                                    // break; this makes it possible to phase through walls when on top of a raised mesh ground, but prevents being snapped out the side of a ramp, as long as the ground collision happens first
                                }
                            }
                            else
                            {
                                // Wall triangle: horizontal push-back (in local space, then rotate back)

                                if (TriangleMesh.ResolveWall(p0, p1, p2, localPosition, localVelocity, triangleData) is
                                    { } wallHit)
                                {
                                    FrameTrace.AddMessage(
                                        triangleData.IsGround
                                            ? $"ground triangle (normal {(float)normalizedNormal.X:F2}, {(float)normalizedNormal.Y:F2}, {(float)normalizedNormal.Z:F2}, groundness {(float)groundness:F2})"
                                            : $"wall triangle (normal {(float)normalizedNormal.X:F2}, {(float)normalizedNormal.Y:F2}, {(float)normalizedNormal.Z:F2})"
                                    );

                                    // Rotate local-space push/impact back to world space
                                    var worldDelta = wallHit.positionDelta.RotateXz(boxMesh.GameObjectXz);
                                    var worldImpact = wallHit.impactComponent.RotateXz(boxMesh.GameObjectXz);
                                    RecordStageImpact(collidable, worldImpact, velocity);

                                    for (int w = 0; w < 4; w++)
                                    {
                                        wheelx[w] += worldDelta.X;
                                        wheelz[w] += worldDelta.Z;
                                    }

                                    _crank[0, k]++;

                                    if (_crank[0, k] > 1)
                                    {
                                        conto.Spark(
                                            wheelx[k],
                                            wheely[k],
                                            wheelz[k],
                                            Scx[k],
                                            Scy[k],
                                            Scz[k],
                                            0,
                                            (int)wheelGround
                                        );

                                        SfxPlayScrape?.Invoke(this, ((int)Scx[k], (int)Scy[k], (int)Scz[k]));
                                    }

                                    var reboundVelocityDelta = worldImpact * (-GetReboundMul(wasMtouch));
                                    Regz(
                                        k,
                                        reboundVelocityDelta.Length() * 1,
                                        conto,
                                        random,
                                        collidable.Index,
                                        new Vector3((float)wheelx[k], (float)wheely[k], (float)wheelz[k])
                                    );
                                    Scx[k] += reboundVelocityDelta.X;
                                    Scz[k] += reboundVelocityDelta.Z;

                                    hitVertical = true;
                                    isWheelTouchingPiece[k] = true;
                                    // break; this makes it possible to phase through walls when on top of a raised mesh ground, but prevents being snapped out the side of a ramp, as long as the ground collision happens first
                                }
                            }
                        }
                    }
                    else if (collidable.TryGetValue(out ShapeHull boxHull))
                    {
                        // TODO later
                    }
                    else if (collidable.TryGetValue(out ShapeRoad boxRoad))
                    {
                        if (candidate == supportIndex && boxRoad.ResolveCollision(position, raisedRoad) is { } collision)
                        {
                            RecordStageSurfaceImpact(collidable, velocity, Up);
                            touching |= 1 << k;
                            ++nGroundedWheels;
                            isWheelGrounded[k] = true;
                            wheelContactNormal[k] = Up;
                            Wtouch = true;
                            Gtouch = true;

                            wheely[k] = collision.newY + wheelGround; // snap wheel to the surface

                            if (!wasMtouch && Scy[k] != 7 * gravity * _tickRate)
                            {
                                fix64 dustMag = Scy[k] / (fix64)(333.33F);
                                if (dustMag > (fix64)(0.3F))
                                    dustMag = (fix64)(0.3F);
                                if (surfaceType == SurfaceType.Road)
                                    dustMag += (fix64)1.1f;
                                else
                                    dustMag += (fix64)1.2f;
                                conto.Dust(
                                    k,
                                    wheelx[k],
                                    wheely[k],
                                    wheelz[k],
                                    (int)Scx[k],
                                    (int)Scz[k],
                                    dustMag * Stat.Simag,
                                    0,
                                    BadLanding && Mtouch,
                                    (int)wheelGround,
                                    collidable.SurfaceType
                                );
                            }

                            GroundScrape(conto, k, wheelx[k], wheely[k], wheelz[k], wheelGround, collidable.SurfaceType);

                            bounceRebound(
                                k,
                                conto,
                                random,
                                collidable.Index,
                                new Vector3((float)wheelx[k], (float)wheely[k], (float)wheelz[k])
                            );
                            isWheelTouchingPiece[k] = true;
                            hitBoxSupport = true;
                        }
                    }
                    else if (collidable.TryGetValue(out ShapeWall boxWall))
                    {
                        if (boxWall.ResolveCollision(position, velocity) is { } collision
                            && (boxWall.Surface != null || !stage.IsJoinedHalfpipeEnd(collidable.Owner, boxWall)))
                        {
                            RecordStageImpact(collidable, collision.impactComponent, velocity);

                            for (int w = 0; w < 4; w++)
                            {
                                wheelx[w] += collision.positionDelta.X;
                                wheely[w] += collision.positionDelta.Y;
                                wheelz[w] += collision.positionDelta.Z;
                            }

                            // sparks and scrapes
                            if (collidable.SurfaceType != SurfaceType.OffRoad)
                                _crank[0, k]++;
                            if (collidable.SurfaceType == SurfaceType.Spikes && random.NextFixed6401() > fix64.Half)
                                _crank[0, k]++;

                            if (_crank[0, k] > 1)
                            {
                                conto.Spark(wheelx[k], wheely[k], wheelz[k], Scx[k], Scy[k], Scz[k], 0, (int)wheelGround);
                                SfxPlayScrape?.Invoke(this, ((int)Scx[k], (int)Scy[k], (int)Scz[k]));
                            }

                            // z rebound CHK5
                            f64Vector3 reboundVelocityDelta = collision.impactComponent * (-GetReboundMul(wasMtouch));
                            Regz(
                                k,
                                reboundVelocityDelta.Length() * collidable.Damage * StageDamage(stage),
                                conto,
                                random,
                                collidable.Index,
                                new Vector3((float)wheelx[k], (float)wheely[k], (float)wheelz[k])
                            );
                            Scx[k] += reboundVelocityDelta.X;
                            Scy[k] += reboundVelocityDelta.Y;
                            Scz[k] += reboundVelocityDelta.Z;

                            Skid = 2;
                            hitVertical = true;
                            hitBoxWall = true;
                            isWheelTouchingPiece[k] = true;

                            if (!collidable.NotWall)
                            {
                                control.Wall = 9999;
                            }

                            if (supportIndex < 0 || hitBoxSupport || ReferenceEquals(collidable.Owner, supportOwner))
                                break;
                        }
                    }
                    else if (collidable.TryGetValue(out ShapeRamp boxRamp))
                    {
                        if (candidate != supportIndex && (supportIndex >= 0 || countedRamp))
                            continue;

                        if (boxRamp.ResolveCollision(position) is { } collision)
                        {
                            countedRamp = true;
                            var liftDivider = 1 + (50 - fix64.Abs(boxRamp.TrackersZy)) / (fix64)30;
                            if (liftDivider < 1)
                                liftDivider = 1;

                            if (collision.zTmp > 0 && collision.zTmp < 200)
                            {
                                FrameTrace.AddMessage(
                                    $"ramp lift: {collision.zTmp} liftDivider: {liftDivider:F2} total: {collision.zTmp / liftDivider}"
                                );
                                Scy[k] -= collision.zTmp / liftDivider;
                            }

                            if (collision.SupportsWheel)
                            {
                                isWheelGrounded[k] = true;
                                // Rotate the ramp's local surface normal into world space.
                                wheelContactNormal[k] = boxRamp.Surface?.Normal
                                                        ?? new f64Vector3(fix64.Zero, fix64.Zero, (fix64)(-1))
                                    .RotateZy((boxRamp.TrackersZy + 90))
                                    .RotateXz(boxRamp.TrackersXz)
                                    .RotateXz(boxRamp.GameObjectXz);
                                RecordStageSurfaceImpact(collidable, velocity, wheelContactNormal[k]);
                            }

                            if (collision.zTmp > -30)
                            {
                                if (collidable.SurfaceType == SurfaceType.OffRoad)
                                    nWheelsDirtRamp++;
                                else
                                    nWheelsRoadRamp++;

                                Wtouch = true;
                                Gtouch = false;

                                GroundScrape(
                                    conto,
                                    k,
                                    wheelx[k],
                                    collision.newPosition.Y + wheelGround,
                                    wheelz[k],
                                    wheelGround,
                                    collidable.SurfaceType
                                );

                                if (!wasMtouch && surfaceType != SurfaceType.Road)
                                {
                                    fix64 dustMag = (fix64)1.4F;
                                    conto.Dust(
                                        k,
                                        collision.newPosition.X,
                                        collision.newPosition.Y + wheelGround,
                                        collision.newPosition.Z,
                                        (int)Scx[k],
                                        (int)Scz[k],
                                        dustMag * Stat.Simag,
                                        0,
                                        BadLanding && Mtouch,
                                        (int)wheelGround,
                                        collidable.SurfaceType
                                    );
                                }
                            }
                            else
                            {
                                nWheelsOverRamp++;
                            }

                            if (collision.SupportsWheel)
                            {
                                wheelx[k] += collision.newPosition.X - position.X;
                                wheely[k] = collision.newPosition.Y + wheelGround;
                                wheelz[k] += collision.newPosition.Z - position.Z;
                                isWheelTouchingPiece[k] = true;
                                hitBoxSupport = true;
                            }
                        }
                    }
                }

                if (!hitVertical && boostDirection != default)
                    wheelBoosts[k] = GetTrackBoost(velocity, boostDirection, wasMtouch);
            }
        }

        if (!hitVertical)
        {
            for (var k = 0; k < 4; k++)
            {
                var boost = wheelBoosts[k];

                if (boost == default)
                    continue;

                Scx[k] += boost.X;
                Scz[k] += boost.Z;
                Skid = 2;
            }
        }

        foreach (var (id, impact) in _stageImpacts)
        {
            if (_lastStageImpact.TryGetValue(id, out var last) && _stageCollisionTick - last < Physics.TargetTps / 5)
                continue;
            _lastStageImpact[id] = _stageCollisionTick;
            stage.ReportObjectHit(Im, impact);
        }

        // All four wheels on ramps of one surface: the car has grip. A wheel crossing the joint
        // between two ramp sections hangs over the next one for a tick, which the original's
        // coarser step mostly skipped, so grip outlasts a gap shorter than one original frame.
        var onRamp = Math.Max(nWheelsDirtRamp, nWheelsRoadRamp);

        if (onRamp == 4)
        {
            Mtouch = true;
            _rampGripTicks = Physics.OriginalTicksPerNewTick - 1;
        }
        else if (_rampGripTicks > 0 && onRamp > 0 && onRamp + nWheelsOverRamp == 4)
        {
            Mtouch = true;
            _rampGripTicks--;
        }
        else
        {
            _rampGripTicks = 0;
        }
    }

    private static (int SupportIndex, f64Vector3 BoostDirection) FindBoxContacts(
        ReadOnlySpan<CollisionShapeRef> collidables,
        in f64Vector3 position,
        in f64Vector3 velocity,
        bool terrain
    )
    {
        var index = -1;
        var highestY = fix64.MaxValue;
        var boostDirection = default(f64Vector3);

        for (var candidate = 0; candidate < collidables.Length; candidate++)
        {
            var shape = collidables[candidate];

            if (shape.Owner is { IsDestroyed: true })
                continue;

            if (shape.TryGetValue(out ShapeWall wall))
            {
                if (boostDirection == default)
                    boostDirection = wall.GetBoostDirection(position, velocity);

                continue;
            }

            fix64 surfaceY;

            if (shape.TryGetValue(out ShapeRoad road) && road.ResolveCollision(position, terrain) is { } roadHit)
                surfaceY = roadHit.newY;
            else if (shape.TryGetValue(out ShapeRamp ramp) && ramp.ResolveCollision(position) is { SupportsWheel: true } rampHit)
                surfaceY = rampHit.newPosition.Y;
            else
                continue;

            // Trackers within one piece keep their authored order. Overlapping pieces can offer a higher surface.
            if (surfaceY < highestY && (index < 0 || !ReferenceEquals(shape.Owner, collidables[index].Owner)))
            {
                highestY = surfaceY;
                index = candidate;
            }
        }

        return (index, boostDirection);
    }

    private f64Vector3 GetTrackBoost(in f64Vector3 velocity, in f64Vector3 direction, bool wasMtouch)
    {
        // Spread the original rebound over the physics ticks and cap it at one full rebound from top speed.
        var rebound = GetReboundMul(wasMtouch);
        var speedLimit = Stat.Swits[2] * (1 + rebound);
        var remaining = speedLimit - fix64.Hypot(velocity.X, velocity.Z);
        var impulse = f64Vector3.Dot(velocity, direction) * rebound * _tickRate;

        return direction * fix64.Clamp(remaining, 0, impulse);
    }

    private fix64 GetReboundMul(bool wasMtouch)
    {
        var reboundMul = fix64.Abs(UMath.Cos(Pxy)) + fix64.Abs(UMath.Cos(Pzy));
        reboundMul /= 4;
        if (reboundMul > (fix64)0.3F)
            reboundMul = (fix64)0.3F;
        if (wasMtouch)
            reboundMul = 0;
        reboundMul += Stat.Bounce - (fix64)0.2f;
        if (reboundMul < (fix64)1.1f)
            reboundMul = (fix64)1.1F;

        return reboundMul;
    }

    private static fix64 HorizontalImpact(fix64 force, fix64 multiplier)
    {
        var scaled = force * multiplier;

        return scaled > 100 ? scaled - 100 : scaled < -100 ? scaled + 100 : fix64.Zero;
    }

    // The read-only car skips Regx/Regz. Route its sound through the same wheel-pair contact.
    private void EmitRemoteImpact(int wheel, fix64 force, fix64 multiplier, ContO local)
    {
        var impact = HorizontalImpact(force, multiplier);
        if (impact != 0)
            EmitCrashSound(wheel, (int)impact, 0, local);
    }

    private int Regx(int i, fix64 f, ContO conto, DeterministicRandom random, int sourceCar = -1)
    {
        if (!_replayingPrediction)
            conto.DamageX(i, f);

        var i110 = 0;
        var abool = true;
        /*if (XTGraphics.Multion == 1 && XTGraphics.Im != Im)
        {
            abool = false;
        }
        if (XTGraphics.Multion >= 2)
        {
            abool = false;
        }
        if (XTGraphics.Lan && XTGraphics.Multion >= 1 && XTGraphics.Isbot[Im])
        {
            abool = true;
        }*/
        f = HorizontalImpact(f, Stat.Dammult);

        if (f != 0)
        {
            Shakedam = (int)((fix64.Abs(f) + Shakedam) * fix64.Half);
            EmitCrashSound(i, (int)f, 0, conto);

            for (var i111 = 0; i111 < DamageSampleGroups; i111++)
            {
                fix64 f112 = 0;

                for (var i113 = 0; i113 < DamageSamplesPerGroup; i113++)
                {
                    f112 = f / 20 * random.NextFixed6401();

                    if (abool)
                    {
                        DamagePoints += (int)fix64.Abs(f112);
                        i110 += (int)fix64.Abs(f112);
                    }
                }
            }
        }

        if (i110 > 0)
            RecordDamageSource(sourceCar);

        return i110;
    }

    private int Regy(
        int i,
        fix64 f,
        ContO conto,
        DeterministicRandom random,
        int soundSurface = -1,
        Vector3? soundPosition = null,
        int sourceCar = -1
    )
    {
        if (!_replayingPrediction)
            conto.DamageY(i, f, Mtouch, _numRoofDamage, RoofDamage);
        var i97 = 0;
        var abool = true;
        /*if (XTGraphics.Multion == 1 && XTGraphics.Im != Im)
        {
            abool = false;
        }
        if (XTGraphics.Multion >= 2)
        {
            abool = false;
        }
        if (XTGraphics.Lan && XTGraphics.Multion >= 1 && XTGraphics.Isbot[Im])
        {
            abool = true;
        }*/
        f *= Stat.Dammult;

        if (f > 100)
        {
            //Record.Recy(i, f, Mtouch, Im);
            f -= 100;
            var i98 = 0;
            var i99 = 0;
            var i100 = conto.Zy;
            var i101 = conto.Xy;

            for ( /**/; i100 < 360; i100 += 360)
            {
            }

            for ( /**/; i100 > 360; i100 -= 360)
            {
            }

            if (i100 < 210 && i100 > 150)
            {
                i98 = -1;
            }

            if (i100 > 330 || i100 < 30)
            {
                i98 = 1;
            }

            for ( /**/; i101 < 360; i101 += 360)
            {
            }

            for ( /**/; i101 > 360; i101 -= 360)
            {
            }

            if (i101 < 210 && i101 > 150)
            {
                i99 = -1;
            }

            if (i101 > 330 || i101 < 30)
            {
                i99 = 1;
            }

            if (i99 * i98 == 0)
            {
                Shakedam = (int)((fix64.Abs(f) + Shakedam) * fix64.Half);
            }

            EmitCrashSound(i, (int)f, i99 * i98, conto, soundSurface, soundPosition);

            if (i99 * i98 == 0 || Mtouch)
            {
                for (var i102 = 0; i102 < DamageSampleGroups; i102++)
                {
                    fix64 f103 = 0;

                    for (var i104 = 0; i104 < DamageSamplesPerGroup; i104++)
                    {
                        f103 = f / 20 * random.NextFixed6401();

                        if (abool)
                        {
                            DamagePoints += (int)fix64.Abs(f103);
                            i97 += (int)fix64.Abs(f103);
                        }
                    }
                }
            }

            if (i99 * i98 == -1)
            {
                if (_numRoofDamage > 0)
                {
                    var dividend = 0;
                    var divisor = 1;

                    for (var i107 = 0; i107 < DamageSampleGroups; i107++)
                    {
                        fix64 f108 = 0;

                        for (var i109 = 0; i109 < DamageSamplesPerGroup; i109++)
                        {
                            f108 = f / 15 * random.NextFixed6401();
                            dividend += (int)f108;
                            divisor++;

                            if (abool)
                            {
                                DamagePoints += (int)fix64.Abs(f108);
                                i97 += (int)fix64.Abs(f108);
                            }
                        }
                    }

                    RoofDamage += dividend / divisor;
                    _numRoofDamage = 0;
                }
                else
                {
                    _numRoofDamage++;
                }
            }
        }

        if (i97 > 0)
            RecordDamageSource(sourceCar);

        return i97;
    }

    private int Regz(
        int i,
        fix64 f,
        ContO conto,
        DeterministicRandom random,
        int soundSurface = -1,
        Vector3? soundPosition = null,
        int sourceCar = -1
    )
    {
        if (!_replayingPrediction)
            conto.DamageZ(i, f);
        var i114 = 0;
        var abool = true;
        /*if (XTGraphics.Multion == 1 && XTGraphics.Im != Im)
        {
            abool = false;
        }
        if (XTGraphics.Multion >= 2)
        {
            abool = false;
        }
        if (XTGraphics.Lan && XTGraphics.Multion >= 1 && XTGraphics.Isbot[Im])
        {
            abool = true;
        }*/
        f = HorizontalImpact(f, Stat.Dammult);

        if (f != 0)
        {
            Shakedam = (int)((fix64.Abs(f) + Shakedam) * fix64.Half);

            EmitCrashSound(i, (int)f, 0, conto, soundSurface, soundPosition);

            for (var i115 = 0; i115 < DamageSampleGroups; i115++)
            {
                fix64 f116 = 0;

                for (var i117 = 0; i117 < DamageSamplesPerGroup; i117++)
                {
                    f116 = f / 20 * random.NextFixed6401();

                    if (abool)
                    {
                        DamagePoints += (int)fix64.Abs(f116);
                        i114 += (int)fix64.Abs(f116);
                    }
                }
            }
        }

        if (i114 > 0)
            RecordDamageSource(sourceCar);

        return i114;
    }

    public void Reseto(int i, ContO conto)
    {
        _stageImpacts.Clear();
        _lastStageImpact.Clear();
        _stageCollisionTick = 0;
        _deathZoneTick = 0;

        if (DepartureReason.HasValue)
            return;
        ResetDamageCredit();
        Cn = i;

        for (var i0 = 0; i0 < 8; i0++)
        {
            _dominate[i0] = false;
            _caught[i0] = false;
        }

        Mxz = 0;
        Cxz = 0;
        Pzy = 0;
        Pxy = 0;
        Speed = 0;

        for (var i1 = 0; i1 < 4; i1++)
        {
            Scy[i1] = 0;
            Scx[i1] = 0;
            Scz[i1] = 0;
        }

        _forca = (fix64.Sqrt(conto.Keyz[0] * conto.Keyz[0] + conto.Keyx[0] * conto.Keyx[0])
                  + fix64.Sqrt(conto.Keyz[1] * conto.Keyz[1] + conto.Keyx[1] * conto.Keyx[1])
                  + fix64.Sqrt(conto.Keyz[2] * conto.Keyz[2] + conto.Keyx[2] * conto.Keyx[2])
                  + fix64.Sqrt(conto.Keyz[3] * conto.Keyz[3] + conto.Keyx[3] * conto.Keyx[3]))
                 / 10000
                 * (Stat.Bounce - (fix64)0.3f);
        Mtouch = false;
        Wtouch = false;
        Txz = 0;
        IsGroundScraping = false;
        _turnXz = 0;
        _pmlt = 1;
        _nmlt = 1;
        _dcnt = 0;
        _rampGripTicks = 0;
        Skid = 0;
        Pushed = false;
        Gtouch = false;
        PressLeft = false;
        PressRight = false;
        PressDown = false;
        PressUp = false;
        StuntState = 0;
        UpComponent = 0;
        DownComponent = 0;
        LeftComponent = 0;
        RightComponent = 0;
        _lxz = 0;
        TotalStuntXy = 0;
        TotalStuntZy = 0;
        TotalStuntXz = 0;
        _tabletopXyOrigin = 0;
        _tabletopZyOrigin = 0;
        RightTabletop = false;
        ForwardTabletop = false;
        BackwardsTabletop = false;
        Powerup = 0;
        _xtpower = 0;
        TabletopCounter = 0;
        CapsizedCounter = 0;
        _tilt = 0;

        for (var i2 = 0; i2 < 4; i2++)
        {
            for (var i3 = 0; i3 < 4; i3++)
            {
                _crank[i2, i3] = 0;
                _lcrank[i2, i3] = 0;
            }
        }

        //Pcleared = CheckPoints.Pcs;
        Nofocus = false;
        Power = 98;
        Lastcolido = 0;
        //CheckPoints.Dested[Im] = 0;
        RoofDamage = 0;
        _numRoofDamage = 0;
        RepairRevision++;
        DamagePoints = 0;
        Cntdest = 0;
        Wasted = false;
        Drowned = false;
        _waterSubmergedTicks = 0;
        _waterDamage = 0;
        _waterEntryDamage = 0;
        _waterHealAccumulator = 0;
        Newcar = false;

        if ( /*Im == XTGraphics.Im*/Im == 0)
        {
            // Medium.Checkpoint = -1;
            // Medium.Lastcheck = false;
        }

        Newedcar = 0;
        _fixes = -1;
        /*if (CheckPoints.Nfix == 1)
        {
            _fixes = 4;
        }
        if (CheckPoints.Nfix == 2)
        {
            _fixes = 3;
        }
        if (CheckPoints.Nfix == 3)
        {
            _fixes = 2;
        }
        if (CheckPoints.Nfix == 4)
        {
            _fixes = 1;
        }*/
    }

    /// <summary>
    /// Seeds pitch/roll (and the jump detector) from an authored spawn rotation. The physics
    /// keeps its own tilt, so assigning the car's <c>Rotation</c> alone is flattened by the
    /// first step. The ground fit then takes over normally.
    /// </summary>
    internal void SeedStartPose(f64Euler rotation)
    {
        Pxy = rotation.Roll.Degrees;
        Pzy = rotation.Pitch.Degrees;
        _dbgPxy = Pxy;
        _dbgPzy = Pzy;
        _dbgXz = rotation.Yaw.Degrees;
        SeedCameraHeading(rotation.Yaw);
    }

    internal void SeedCameraHeading(f64AngleSingle yaw)
    {
        Cxz = yaw.Degrees;
        Mxz = Cxz;
        StaticCameraXz = Cxz;
    }

    public void FinishedFix()
    {
        if (DepartureReason.HasValue)
            return;
        ResetDamageCredit();
        _deathZoneTick = 0;
        _waterSubmergedTicks = 0;
        _waterDamage = 0;
        _waterEntryDamage = 0;
        _waterHealAccumulator = 0;
        RoofDamage = 0;
        _numRoofDamage = 0;
        RepairRevision++;
        DamagePoints = 0;
        Cntdest = 0;
        Wasted = false;
        Drowned = false;
        Newcar = true;

        if (_fixes > 0)
        {
            _fixes--;
        }
    }
}

[PluginVisible(Visible.IncludingAnyGenericInstantiationAndAllMembersOfType)]
public readonly struct Array2D<T>(int rows, int columns) : IEnumerable<T>
{
    private struct ArrayEnumerator : IEnumerator<T>, ICloneable
    {
        private readonly T[] _array;
        private int _index;

        internal ArrayEnumerator(T[] array)
        {
            _array = array;
            _index = -1;
        }

        public object Clone()
        {
            return MemberwiseClone();
        }

        public bool MoveNext()
        {
            int index = _index + 1;
            int length = _array.Length;

            if (index >= length)
            {
                _index = length;

                return false;
            }

            _index = index;

            return true;
        }

        public T Current
        {
            get
            {
                int index = _index;
                var array = _array;

                if (index < 0)
                {
                    ThrowEnumerationNotStarted();
                }
                else if (index >= array.Length)
                {
                    ThrowEnumerationEnded();
                }

                return array[index];

                [DoesNotReturn]
                void ThrowEnumerationNotStarted()
                {
                    throw new InvalidOperationException("Enumeration not started");
                }

                [DoesNotReturn]
                void ThrowEnumerationEnded()
                {
                    throw new InvalidOperationException("Enumeration ended");
                }
            }
        }

        public void Reset()
        {
            _index = -1;
        }

        object? IEnumerator.Current => Current;

        public void Dispose()
        {
        }
    }

    private readonly T[] _arr = new T[rows * columns];

    public T this[int row, int column]
    {
        get => _arr[row + (column * rows)];
        set => _arr[row + (column * rows)] = value;
    }

    public T this[int index]
    {
        get => _arr[index];
        set => _arr[index] = value;
    }

    public IEnumerator<T> GetEnumerator()
    {
        return new ArrayEnumerator(_arr);
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return _arr.GetEnumerator();
    }
}
