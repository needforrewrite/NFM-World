using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Gamemodes;

namespace NFMWorldLibrary.Navigation;

[PluginVisible]
public sealed partial class NavigationDriver
{
    private readonly BackendStage _stage;
    private readonly bool _lapHasAircheck;
    private readonly ClientSidePlayer _player;

    /// <summary>The car the plan was made for. A gamemode can swap it during the race.</summary>
    private BackendCar? _plannedCar;
    private bool _planOutdated;
    private StageNavigation Nav => _stage.Navigation;

    private enum GoalKind
    {
        Gate,
        Point,
        Hoop,
        Intercept
    }

    private GoalKind _goalKind;
    private GoalKind _chosenKind;
    private int _chosenIndex = -1;
    private int _chosenCkpt = -1;
    private fix64 _chosenX, _chosenZ, _chosenY;
    private int _goalIndex = -1;
    private int _ramPinned;
    private int _ramBackoff;

    // Steering straight at a target, which needs no route.
    private bool _pursuing;
    private int _gateIndex = -1;
    private int _patrolGate = -1;
    private fix64 _goalX, _goalZ, _goalY;
    private int _goalTotalCheckpoint = int.MinValue;
    private long _routeRevision = -1;
    private List<(fix64 X, fix64 Y, fix64 Z)> _route = [];
    private double _routeCost;
    private bool _hasRoute;
    private bool _unreachable;
    private string _unreachableReason = "";
    private int _tick;
    private fix64 _lastX, _lastZ;
    private bool _hasLastPos;
    private int _stuckSamples, _stuckCount;
    private fix64 _slowX, _slowZ;
    private int _slowTick;
    private int _unreachSince = -1;
    private int _slowCount;
    private fix64 _slow2X, _slow2Z;
    private int _slow2Tick, _slow2Count;
    private fix64 _sampleX, _sampleZ;
    private double _sampleRouteDist;
    private List<(fix64 X, fix64 Y, fix64 Z)>? _sampleRouteRef;
    private double _lastHeadingD;
    private int _reverseTicks;
    private bool _reverseLeft;
    private bool _revLatched;
    private bool _revLatchedLeft;
    private bool _contLatched;
    private bool _contLeft;
    private bool _wpActive;
    private double _wpTt;
    private int _wpSuppGate = -1;
    private int _wpSuppTotal = -1;
    private bool _stgWpActive;
    private fix64 _stgWpX;
    private fix64 _stgWpZ;
    private int _lipStallTicks;
    private double _stageRunUpMul = 1;
    private int _stageMulCkpt = -1;
    private int _wpGate;
    private int _wpTotal;
    private fix64 _wpX;
    private fix64 _wpZ;
    private int _stuckEpisodes;
    private long _episodeTick;
    private long _recoverUntil;
    private fix64 _recoverX;
    private fix64 _recoverZ;
    private fix64 _recoverY;
    private bool _recoverActive;
    private bool _stagingActive;
    private int _recoveries;
    private int _recoverCkpt;
    private fix64 _avoidX;
    private fix64 _avoidZ;
    private double _avoidDirX;
    private double _avoidDirZ;
    private long _avoidUntil;
    private double _avoidRadius;
    private readonly HashSet<long> _avoidExempt = [];
    private long _buildingSince;
    private int _buildingGate = -1;
    private int _buildingTotal = -1;
    private int _attackSlot = -1;
    private fix64 _targetPrevX, _targetPrevZ;
    private double _targetVelX, _targetVelZ;
    private bool _hasTargetVel;
    private NavigationStatus _status = NavigationStatus.Driving;
    private string _statusTarget = "";
    private double _targetSpeedNow;
    private (fix64 X, fix64 Y, fix64 Z) _jumpLip, _jumpLanding;
    private bool _jumpActive, _jumpAirborne, _jumpStunt, _jumpBoost, _jumpTouched;
    private bool _jumpSustainBoost;
    private bool _jumpAltitudeHold;
    private double _jumpAltitude;
    private int _groundedTicks;
    private double _jumpSpeedMax;
    private double _jumpSpeedMin;

    // The window's upper edge is where a flight first clips overhead geometry, so aim inside it.
    private double JumpEntrySpeed => _jumpSpeedMin + (_jumpSpeedMax - _jumpSpeedMin) * 0.7;
    private int _jumpCooldown;
    private int _retryTick;
    private bool _planToLip;
    private int _progressSeg;

    // Furthest point of a gate's cached route this car has joined or passed; rejoining never goes behind it.
    private int _cachedGate = -1;
    private int _cachedGateTotal = int.MinValue;
    private int _cachedBase;
    private bool _useOverride;
    private fix64 _overrideX, _overrideZ;
    private int _jumpLandingOwner = -1;
    private bool _jumpValidated;
    private LaunchCandidate _jumpCandidate;
    private int _searchStarts;
    private bool _entryActive;
    private bool _launchPathActive;
    private List<(fix64 X, fix64 Y, fix64 Z)> _launchPath = [];
    private List<double> _launchWant = [];
    private int _launchPathIdx;
    private double _launchDirX, _launchDirZ;
    private string _entryKey = "";
    private List<(fix64 X, fix64 Y, fix64 Z)> _entryRoute = [];
    private fix64 _entryStartX, _entryStartZ;
    private double _entryTanX, _entryTanZ;
    private List<(fix64 X, fix64 Y, fix64 Z)> _portalWps = [];
    private List<double> _portalCum = [];
    private string _portalKey = "";

    private enum DrivePhase
    {
        Planning,
        Following,
        Staging,
        Launching,
        Airborne,
        Recovering,
        Unreachable
    }

    private DrivePhase _phase = DrivePhase.Planning;

    private void EnterPhase(DrivePhase next)
    {
        _phase = next;

        if (next == DrivePhase.Recovering)
        {
            _portalKey = "";
            _portalWps = [];
            _portalCum = [];
        }
    }

    private NavigationProbe.VJumpSession? _vSession;
    private int _slot = -1;
    private double _gateMinDist = double.MaxValue;
    private bool _gateMissed;
    private int _lastTotalCheckpoint = int.MinValue;
    private readonly List<(float X, float Y, float Z)> _arcScratch = [];
    private readonly List<double> _cumScratch = [];
    private int _smoothBudget;
    private NavigationSnapshotData? _snap;
    private List<(fix64 X, fix64 Y, fix64 Z)>? _snapRouteFor;
    private long _snapRouteRevision = -1;
    private int _snapSupportTick = -1000;
    private long _upriseRevision = -1;
    private readonly List<(double X, double Z)> _uprisePoints = [];

    internal NavigationDriver(BackendStage stage, ClientSidePlayer player)
    {
        _stage = stage;
        _player = player;

        foreach (var gate in stage.Checkpoints)
        {
            if (World.Ground - gate.Position.Y > 1200)
            {
                _lapHasAircheck = true;

                break;
            }
        }
    }

    public void ClearState()
    {
        _route = [];
        _hasLastPos = false;
        _hasRoute = false;
        _sFinished = true;
        _recoverActive = _rechargeActive = _wasteRampActive = false;
        _joinPlanActive = _launchHoldActive = _planToLip = false;
        _unreachable = false;
        _jumpActive = false;
        _jumpAirborne = false;
        _groundedTicks = _jumpCooldown = _lipStallTicks = 0;
        _vSession = null;
        _jumpBoost = false;
        _launchPathActive = false;
        _launchPath = [];
        _launchWant = [];
        _portalKey = "";
        _portalWps = [];
        _portalCum = [];
        _patrolGate = -1;
        _reverseTicks = 0;
        _status = NavigationStatus.Driving;
        _joinKey = "";
        _joinLineActive = false;
        _joinStageValid = false;
        _leadCapActive = false;
        Nav.Snapshots.Remove(_slot);
    }

    /// <summary>
    /// The lap has a checkpoint hanging well above the ground, so speed (and the power behind it) decides
    /// whether the car makes it. Power drains as its cube, so it has to be kept topped up the whole lap.
    /// </summary>
    [PluginVisible]
    public bool LapHasAircheck => _lapHasAircheck;

    /// <summary>The car is flying, or about to fly, a jump the probe validated to reach a gate.</summary>
    [PluginVisible]
    public bool FlyingValidatedJump => _jumpActive && _jumpValidated;

    /// <summary>Whether the last decision steered along a route, and so <see cref="AimOffset"/> holds.</summary>
    [PluginVisible]
    public bool HasAim { get; private set; }

    /// <summary>Degrees the route's aim point lies off the nose; positive is a turn to the left key.</summary>
    [PluginVisible]
    public double AimOffset { get; private set; }

    private NavigationRampStyle _rampStyle;

    /// <summary>Advances the opening route search without acting as if the car has already started driving.</summary>
    [PluginVisible]
    public bool PrepareOpeningRoute(IReadOnlyList<ClientSidePlayer> players, NavigationIntent intent)
    {
        if (_player.Car is not { } car || _stage.Checkpoints.Count == 0)
            return true;

        if (!ReferenceEquals(_plannedCar, car))
        {
            ChooseGoal(players, intent, car);
            var y = ApproxPosSpaceY(car);

            if (_goalKind != GoalKind.Gate
                || fix64.Abs(_goalY - World.Ground) > 1200
                || !Nav.TryGetSupportNear(car.Position.X, car.Position.Z, y, out var support)
                || fix64.Abs(support.Y - y) > 600)
                return true;

            _plannedCar = car;
        }

        return _hasRoute || TryPlan(car, intent) || _sFinished && _portalWork is null;
    }

    [PluginVisible]
    public NavigationDecision Step(IReadOnlyList<ClientSidePlayer> players, NavigationIntent intent)
    {
        var car = _player.Car;
        _tick++;
        HasAim = false;
        _rampStyle = intent.Ramps;
        for (var i = 0; i < players.Count; i++)
            if (ReferenceEquals(players[i], _player))
                _slot = i;

        if (car is null || car.Wasted || car.HasLeftRace)
        {
            ClearState();
            _status = NavigationStatus.Driving;
            UpdateSnapshot(car, intent);

            return NavigationDecision.Neutral();
        }

        var mad = car.CarPhysics;

        if (_hasLastPos)
        {
            var dx = (double)(car.Position.X - _lastX);
            var dz = (double)(car.Position.Z - _lastZ);

            if (dx * dx + dz * dz > 3000.0 * 3000.0)
            {
                ClearState();
                _gateMissed = false;
            }
        }

        var grounded = mad.Mtouch || mad.Wtouch || mad.Gtouch || mad.OnGroundPlane;

        if (!ReferenceEquals(_plannedCar, car))
        {
            _planOutdated = _plannedCar is not null;
            _plannedCar = car;
        }

        // Launch speeds, run-ups and jumps are worked out for one car. A flight already under way is finished.
        if (_planOutdated && grounded)
        {
            _planOutdated = false;
            _entryActive = false;
            _jumpValidated = false;
            ClearState();
        }

        if (!_jumpActive)
            _jumpTouched = false;

        if (!grounded && _jumpActive)
        {
            _groundedTicks = 0;
            var jdxA = (double)_jumpCandidate.DX;
            var jdzA = (double)_jumpCandidate.DZ;
            var jlA = Math.Sqrt(jdxA * jdxA + jdzA * jdzA);

            if (jlA > 1e-6)
            {
                var alongA = ((double)(car.Position.X - _jumpLip.X) * (jdxA / jlA)
                              + (double)(car.Position.Z - _jumpLip.Z)
                              * (jdzA
                                 / jlA));
                if (alongA > -300)
                    _jumpAirborne = true;
            }
        }

        if (grounded && _jumpAirborne)
        {
            _jumpTouched = true;
            _groundedTicks++;

            if (_groundedTicks >= 12)
            {
                _groundedTicks = 0;
                var landedFar = !(Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var ls)
                                  && ls
                    .OwnerIndex
                                  != _jumpCandidate.OwnerIndex
                                  && fix64.Abs(ls.Y - _jumpLanding.Y) <= 600);
                _jumpAirborne = false;
                _jumpActive = false;
                _jumpValidated = false;
                _jumpBoost = false;
                _planToLip = false;
                _hasRoute = false;
                _launchPathActive = false;
                _entryActive = false;

                if (landedFar)
                {
                    var dirX = (double)(_jumpLanding.X - _jumpLip.X);
                    var dirZ = (double)(_jumpLanding.Z - _jumpLip.Z);
                    var dl = Math.Sqrt(dirX * dirX + dirZ * dirZ);

                    if (dl > 1)
                    {
                        _overrideX = _jumpLip.X - (fix64)(dirX / dl * 12000);
                        _overrideZ = _jumpLip.Z - (fix64)(dirZ / dl * 12000);
                        var perpX = dirZ / dl;
                        var perpZ = -dirX / dl;
                        var side = Math.Clamp(
                            ((double)(car.Position.X - _overrideX)) * perpX + ((double)(car.Position.Z - _overrideZ)) * perpZ,
                            -4000,
                            4000
                        );
                        _overrideX += (fix64)(perpX * side);
                        _overrideZ += (fix64)(perpZ * side);
                    }

                    _jumpCooldown = 0;
                }
                else if (car.TotalCheckpoint == _goalTotalCheckpoint && _goalKind != GoalKind.Gate)
                    _jumpCooldown = 378;
            }
        }

        if (car.TotalCheckpoint != _stageMulCkpt)
        {
            _stageMulCkpt = car.TotalCheckpoint;
            _stageRunUpMul = 1;
        }

        if (_planToLip && grounded && Math.Abs((double)mad.Speed) < 50)
            _lipStallTicks++;
        else
            _lipStallTicks = 0;

        if (_lipStallTicks > 60)
        {
            _lipStallTicks = 0;
            _stageRunUpMul = Math.Min(_stageRunUpMul * 1.5, 4);
            _launchPathActive = _entryActive = false;
            _jumpActive = false;
            _planToLip = false;
            _hasRoute = false;
            _jumpBoost = false;
            _jumpCooldown = 378;
            _useOverride = false;
        }

        var decision = StepGround(players, intent, car, grounded);
        _lastX = car.Position.X;
        _lastZ = car.Position.Z;
        _hasLastPos = true;
        _status = decision.Status;
        UpdateSnapshot(car, intent);

        return decision;
    }

    private int _airborneTicks;
    private bool _climbing;

    private NavigationDecision StepGround(
        IReadOnlyList<ClientSidePlayer> players,
        NavigationIntent intent,
        BackendCar car,
        bool grounded
    )
    {
        var mad = car.CarPhysics;
        _leadCapActive = false;
        _wantsRepair = intent.WantsRepair;
        if (!grounded)
            _airborneTicks++;
        else
            _airborneTicks = 0;
        _stepX = (double)(car.Position.X - _stepFrom.X);
        _stepY = (double)(car.Position.Y - _stepFrom.Y);
        _stepZ = (double)(car.Position.Z - _stepFrom.Z);
        _stepFrom = car.Position;
        if (_jumpCooldown > 0)
            _jumpCooldown--;

        if (!grounded)
        {
            if (_rechargeActive && _wasteRampActive)
            {
                var rcx = (double)(car.Position.X - _wasteLipX);
                var rcz = (double)(car.Position.Z - _wasteLipZ);

                if (_rechargeArrived && rcx * _wasteDirX + rcz * _wasteDirZ > -100)
                    _rechargeAirTicks++;
            }

            _status = _jumpActive ? NavigationStatus.Airborne : NavigationStatus.Driving;
            var airLeft = false;
            var airRight = false;

            var airGate = _jumpActive ? PendingAirGate(car) : null;

            if (_jumpActive)
            {
                var aimX = _jumpLanding.X;
                var aimZ = _jumpLanding.Z;
                fix64 laneX = _goalX;
                fix64 laneZ = _goalZ;
                double fxA = 0.0, fzA = 1.0;
                var laneNow = false;

                if (_goalKind == GoalKind.Gate
                    && _stage.Checkpoints.Count > 0
                    && Math.Abs((double)_goalY - World.Ground)
                    > 1200)
                {
                    laneNow = true;
                    var gyawB = (double)_stage.Checkpoints[_goalIndex].Rotation.Xz.Degrees * Math.PI / 180;
                    fxA = -Math.Sin(gyawB);
                    fzA = Math.Cos(gyawB);
                }
                else if (_planToLip)
                {
                    var jdxB = (double)(_jumpLanding.X - _jumpLip.X);
                    var jdzB = (double)(_jumpLanding.Z - _jumpLip.Z);
                    var jlB = Math.Sqrt(jdxB * jdxB + jdzB * jdzB);

                    if (jlB > 1)
                    {
                        var jfx = jdxB / jlB;
                        var jfz = jdzB / jlB;
                        var relXb = (double)(car.Position.X - _jumpLip.X);
                        var relZb = (double)(car.Position.Z - _jumpLip.Z);
                        var latB = relXb * jfz - relZb * jfx;
                        var alongB = relXb * jfx + relZb * jfz;

                        if (Math.Abs(latB) > 100)
                        {
                            aimX = _jumpLip.X + (fix64)(jfx * (alongB + 4000) - jfz * latB);
                            aimZ = _jumpLip.Z + (fix64)(jfz * (alongB + 4000) + jfx * latB);
                        }
                    }
                }

                if (airGate is not null)
                {
                    aimX = airGate.Position.X;
                    aimZ = airGate.Position.Z;
                }
                else if (laneNow && _planToLip && !_jumpBoost)
                {
                    var jdx = (double)_jumpCandidate.DX;
                    var jdz = (double)_jumpCandidate.DZ;
                    var jlen = Math.Sqrt(jdx * jdx + jdz * jdz);

                    if (jlen > 1e-6)
                    {
                        aimX = car.Position.X + (fix64)(jdx / jlen * 5000);
                        aimZ = car.Position.Z + (fix64)(jdz / jlen * 5000);
                    }
                }

                var off = AngleDiff(HeadingDeg(car), AimDegTo(car, aimX, aimZ));
                airLeft = off > 3;
                airRight = off < -3;
            }

            if (!_jumpActive)
            {
                var airAimX = _goalX;
                var airAimZ = _goalZ;

                if (_route.Count > 1)
                {
                    var riA = Math.Clamp(_progressSeg + 1, 1, _route.Count - 1);
                    airAimX = _route[riA].X;
                    airAimZ = _route[riA].Z;
                }

                var offAir = AngleDiff(HeadingDeg(car), AimDegTo(car, airAimX, airAimZ));
                airLeft = offAir > 3;
                airRight = offAir < -3;
            }

            if (FlyThroughHoop(car, intent) is { } hoopFlight)
                return hoopFlight;

            if (!_jumpActive && FallsShortOfBarrier(car, intent) is { } lift)
                return new NavigationDecision(
                    lift,
                    lift,
                    airLeft,
                    airRight,
                    lift && mad.StuntState != 2,
                    _status,
                    false,
                    false,
                    _gateMissed,
                    HasPowerRoute(car, intent),
                    AirBoost: true
                );

            if (_jumpActive && _jumpAltitudeHold)
            {
                var altOn = (double)car.Position.Y + (double)mad.SummedWheelVelocity.Y * 0.1 > _jumpAltitude;
                var entering = mad.StuntState != 2;

                return new NavigationDecision(
                    entering || altOn,
                    entering || altOn,
                    false,
                    false,
                    entering,
                    _status,
                    false,
                    false,
                    _gateMissed,
                    HasPowerRoute(car, intent),
                    AirBoost: true
                );
            }

            var airBoost = _jumpActive && _jumpBoost && intent.AllowStunt;
            var ordinaryJump = _jumpActive
                               && !airBoost
                               && _jumpAirborne
                               && _goalKind == GoalKind.Gate
                               && _goalY >= World.Ground - 100
                               && _jumpLanding.Y >= _jumpLip.Y;
            // Y grows downward. Lift only while below the owed gate: held above it, Down carried a car
            // that left Evil Clown's reverse ramp at a validated speed 1300 over the gate and off the deck.
            var belowAirGate = airGate is not null && car.Position.Y > airGate.Position.Y - 300;
            var boostOn = airBoost
                          && !_jumpTouched
                          && (belowAirGate
                              || (airGate is null && _jumpSustainBoost)
                              || ApproxPosSpaceY(car)
                              > _jumpLanding.Y
                              + 25);
            var upAir = airBoost ? boostOn : _jumpActive;
            var handbAir = boostOn && intent.AllowStunt && mad.StuntState != 2;

            return new NavigationDecision(
                upAir,
                boostOn,
                airLeft,
                airRight,
                handbAir,
                _status,
                intent.AllowStunt && (_jumpActive && _jumpStunt || ordinaryJump),
                false,
                _gateMissed,
                HasPowerRoute(car, intent),
                airBoost,
                intent.AllowStunt
                && (_rechargeActive
                    || ordinaryJump
                    || (!_jumpActive && _airborneTicks >= 4 && mad.SummedWheelVelocity.Y < 0))
            );
        }

        if (_launchPathActive)
        {
            if (_jumpAirborne)
                return NavigationDecision.Neutral() with { Up = true };
            if (car.TotalCheckpoint == _joinPlanCkpt && Nav.Revision == _launchRevision)
                return FollowLaunchPath(car, intent);

            _launchPathActive = _entryActive = _jumpActive = _planToLip = _jumpBoost = false;
            _hasRoute = false;
        }

        if (_rechargeActive)
        {
            var pastLip = (double)(car.Position.X - _wasteLipX) * _wasteDirX
                          + (double)(car.Position.Z - _wasteLipZ) * _wasteDirZ;

            // A ramp facing the car counts as crossed from the start; wait until the run-up begins.
            if (!_rechargeArrived
                && pastLip < 0
                && DistXZ(car.Position.X, car.Position.Z, _wasteApproachX, _wasteApproachZ) < 2000)
            {
                _rechargeArrived = true;
                _rechargeTicks = 0;
            }

            if (car.TotalCheckpoint != _rechargeCheckpoint
                || mad.Power >= 90
                || _rechargeAirTicks >= 8
                || _rechargeArrived && pastLip > car.MaxRadius
                || ++_rechargeTicks > (_rechargeArrived ? 900 : 2400))
            {
                if (car.TotalCheckpoint == _rechargeCheckpoint && mad.Power < 90 && _rechargeAirTicks < 45)
                {
                    var bad = false;

                    for (var i = 0; i < _badRechargeRamps.Count; i++)
                    {
                        var b = _badRechargeRamps[i];

                        if (fix64.Abs(b.X - _wasteLipX) < 500 && fix64.Abs(b.Z - _wasteLipZ) < 500)
                        {
                            _badRechargeRamps[i] = (b.X, b.Z, _tick + 2400);
                            bad = true;

                            break;
                        }
                    }

                    if (!bad)
                        _badRechargeRamps.Add((_wasteLipX, _wasteLipZ, _tick + 2400));
                }

                _rechargeActive = _wasteRampActive = false;
                _hasRoute = false;
                _sFinished = true;
                _unreachable = false;
            }
        }
        else if (_wasteRampActive)
        {
            _wasteRampTicks++;
            var pastW = (double)(car.Position.X - _wasteLipX) * _wasteDirX
                        + (double)(car.Position.Z - _wasteLipZ) * _wasteDirZ;
            var dAppW = DistXZ(car.Position.X, car.Position.Z, _wasteApproachX, _wasteApproachZ);
            // Only count crossing the lip once the car has reached the approach; a ramp picked
            // ahead of the car projects past its lip immediately while it drives round to the run-up.
            var crossed = dAppW < 3800 && pastW > car.MaxRadius;

            if (crossed || _wasteRampTicks > 1200)
            {
                _wasteRampActive = false;
                _wasteRampTicks = 0;
                _hasRoute = false;
                _sFinished = true;
                _unreachable = false;
            }
        }

        TrackOvershoot(car, intent);

        // Knocked into a spin: steering does nothing until the car has slowed down.
        var yaw = (double)car.Rotation.Xz.Degrees;
        var spin = Math.Abs(yaw - _lastYaw);
        _lastYaw = yaw;

        if (mad.DamagePoints > _lastDamage)
        {
            _damagedTick = _tick;
            if (mad.LastDamageFrom >= 0)
                _hitTick = _tick;
        }

        _lastDamage = mad.DamagePoints;

        if (grounded && !intent.Wasting && _tick - _hitTick < 200 && spin > 6 && spin < 90 && Math.Abs((double)mad.Speed) > 40)
        {
            _status = NavigationStatus.Recovering;

            return new NavigationDecision(
                mad.Speed < 0,
                mad.Speed > 0,
                false,
                false,
                false,
                NavigationStatus.Recovering,
                false,
                false,
                _gateMissed,
                HasPowerRoute(car, intent)
            );
        }

        if (_reverseTicks > 0)
        {
            _reverseTicks--;
            if (_reverseTicks == 0)
                EnterPhase(DrivePhase.Planning);
            _status = NavigationStatus.Recovering;

            return new NavigationDecision(
                false,
                true,
                _reverseLeft,
                !_reverseLeft,
                false,
                NavigationStatus.Recovering,
                false,
                false,
                _gateMissed,
                HasPowerRoute(car, intent)
            );
        }

        var climbing = _climbing;
        _climbing = false;
        var pursuing = _pursuing && _ramBackoff == 0;
        _pursuing = false;

        if (intent.Waiting)
        {
            _stuckSamples = _stuckCount = _slowCount = _slow2Count = 0;
            _slowTick = _slow2Tick = 0;
        }
        else if ((((_hasRoute || climbing || pursuing) && _status == NavigationStatus.Driving)
                  || (_status == NavigationStatus.ApproachingJump && !_jumpActive && Math.Abs((double)mad.Speed) < 50)
                  || (_unreachable
                      && _unreachSince >= 0
                      && (intent.Wasting || _stage.Checkpoints.Count > 0)
                      && _tick - _unreachSince > (intent.Wasting ? 1800 : 120))
                  || (_status
                      == NavigationStatus
                      .Building
                      && _buildingSince
                      > 0
                      && _tick
                      - _buildingSince
                      > 120
                      && !_launchHoldActive
                      && !_jumpActive
                      && Math
                      .Abs((double)mad.Speed)
                      < 50))
                 && TrackStuck(car))
        {
            if (_recoverActive)
            {
                _reverseTicks = -2;
                EnterPhase(DrivePhase.Recovering);
            }
            else
            {
                _reverseTicks = -2;
                EnterPhase(DrivePhase.Recovering);
                if (_tick - _episodeTick < 1800)
                    _stuckEpisodes++;
                else
                    _stuckEpisodes = 1;
                _episodeTick = _tick;
                {
                    _avoidX = car.Position.X;
                    _avoidZ = car.Position.Z;
                    var gdX2 = (double)(_goalX - _avoidX);
                    var gdZ2 = (double)(_goalZ - _avoidZ);
                    var gl22 = Math.Sqrt(gdX2 * gdX2 + gdZ2 * gdZ2);

                    if (gl22 > 1e-6)
                    {
                        _avoidDirX = gdX2 / gl22;
                        _avoidDirZ = gdZ2 / gl22;
                    }

                    _avoidUntil = _tick + 5400 + 1800 * Math.Min(_stuckEpisodes, 4);
                    _avoidRadius = Math.Clamp(car.MaxRadius * 0.5 * _stuckEpisodes, 300, 1200);
                }

                if (_stuckEpisodes >= 3
                    && _gateIndex >= 0
                    && _gateIndex < _stage.Checkpoints.Count
                    && (_chosenKind
                        == GoalKind
                        .Gate
                        || _useOverride))
                {
                    var cntR = _stage.Checkpoints.Count;
                    var prevR = _stage.Checkpoints[(_gateIndex - 1 + cntR) % cntR].Position;
                    var gateR = _stage.Checkpoints[_gateIndex].Position;
                    var vxR = (double)(gateR.X - prevR.X);
                    var vzR = (double)(gateR.Z - prevR.Z);
                    var wxR = (double)(car.Position.X - prevR.X);
                    var wzR = (double)(car.Position.Z - prevR.Z);
                    var len2R = vxR * vxR + vzR * vzR;
                    var ttR = len2R <= 0 ? 0 : Math.Clamp((wxR * vxR + wzR * vzR) / len2R, 0, 1);

                    if (Math.Abs((double)gateR.Y - World.Ground) > 1200)
                    {
                        var gyawR = (double)_stage.Checkpoints[_gateIndex].Rotation.Xz.Degrees * Math.PI / 180;
                        var fxR = -Math.Sin(gyawR);
                        var fzR = Math.Cos(gyawR);
                        _recoverX = gateR.X - (fix64)(fxR * 20000);
                        _recoverZ = gateR.Z - (fix64)(fzR * 20000);
                    }
                    else
                    {
                        _recoverX = prevR.X + (fix64)(vxR * ttR);
                        _recoverZ = prevR.Z + (fix64)(vzR * ttR);
                    }

                    _recoverX = _recoverX<Nav.MinX + 1000 ? Nav.MinX + 1000 : _recoverX> Nav.MaxX - 1000 ? Nav.MaxX
                                                                                                           - 1000 : _recoverX;
                    _recoverZ = _recoverZ<Nav.MinZ + 1000 ? Nav.MinZ + 1000 : _recoverZ> Nav.MaxZ - 1000 ? Nav.MaxZ
                                                                                                           - 1000 : _recoverZ;
                    _recoverY = ApproxPosSpaceY(car);

                    if (car.TotalCheckpoint == _recoverCkpt)
                        _recoveries++;
                    else
                    {
                        _recoverCkpt = car.TotalCheckpoint;
                        _recoveries = 1;
                    }

                    if (_recoveries >= 2)
                    {
                        _avoidX = car.Position.X;
                        _avoidZ = car.Position.Z;
                        var gdX = (double)(_goalX - _avoidX);
                        var gdZ = (double)(_goalZ - _avoidZ);
                        var gl2 = Math.Sqrt(gdX * gdX + gdZ * gdZ);

                        if (gl2 > 1e-6)
                        {
                            _avoidDirX = gdX / gl2;
                            _avoidDirZ = gdZ / gl2;
                        }

                        _avoidUntil = _tick + 5400 + 1800 * Math.Min(_recoveries, 4);
                        _avoidRadius = Math.Clamp(car.MaxRadius * 0.5 * _recoveries, 300, 1200);
                        _avoidExempt.Clear();

                        if (_hasRoute)
                        {
                            for (var si = 0; si <= _progressSeg && si + 1 < _route.Count; si++)
                            {
                                var pa = _route[si];
                                var pb = _route[si + 1];
                                var segLen = Math.Sqrt(Math.Pow((double)(pb.X - pa.X), 2) + Math.Pow((double)(pb.Z - pa.Z), 2));
                                var steps = Math.Max(1, (int)(segLen / 50));

                                for (var sj = 0; sj <= steps; sj++)
                                {
                                    var fx2 = pa.X + (fix64)(((double)(pb.X - pa.X)) * sj / steps);
                                    var fz2 = pa.Z + (fix64)(((double)(pb.Z - pa.Z)) * sj / steps);
                                    var ccx = StageNavigation.CellOf(fx2);
                                    var ccz = StageNavigation.CellOf(fz2);
                                    for (var ox = -1; ox <= 1; ox++)
                                    for (var oz = -1; oz <= 1; oz++)
                                        _avoidExempt.Add(((long)(ccx + ox) << 32) | (uint)(ccz + oz));
                                }
                            }
                        }
                    }

                    if (_hasRoute && _progressSeg + 1 < _route.Count)
                    {
                        var bp = _route[_progressSeg + 1];
                        _recoverX = bp.X;
                        _recoverZ = bp.Z;
                        _recoverY = bp.Y;
                    }

                    _recoverActive = true;
                    _avoidUntil = 0;
                    _recoverUntil = _tick + 900;
                    _stuckEpisodes = 0;
                    _hasRoute = false;
                    _unreachable = false;
                    _reverseTicks = 0;
                }
            }
        }

        if (_reverseTicks == -2)
        {
            if (ReverseSafe(car))
            {
                _hasRoute = false;
                _reverseTicks = 40 + 40 * Math.Min(_stuckEpisodes, 4);
                var off = AngleDiff(
                    HeadingDeg(car),
                    AimDegTo(
                        car,
                        _route.Count > 0 ? _route[^1].X : car.Position.X,
                        _route.Count > 0 ? _route[^1].Z : car.Position.Z
                    )
                );
                _reverseLeft = off < 0;
                _status = NavigationStatus.Recovering;

                return new NavigationDecision(
                    false,
                    true,
                    _reverseLeft,
                    !_reverseLeft,
                    false,
                    NavigationStatus.Recovering,
                    false,
                    false,
                    _gateMissed,
                    HasPowerRoute(car, intent)
                );
            }
            else
            {
                var radR = HeadingDeg(car) * Math.PI / 180;
                var fxR2 = -Math.Sin(radR);
                var fzR2 = Math.Cos(radR);
                _smoothBudget = 20000;
                var rearX = car.Position.X - (fix64)(fxR2 * 1800);
                var rearZ = car.Position.Z - (fix64)(fzR2 * 1800);
                var rlX = rearX - (fix64)(fzR2 * 1800);
                var rlZ = rearZ + (fix64)(fxR2 * 1800);
                var rrX = rearX + (fix64)(fzR2 * 1800);
                var rrZ = rearZ - (fix64)(fxR2 * 1800);
                var clearRl = SegmentClear(
                    (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                    (rlX, ApproxPosSpaceY(car), rlZ),
                    car,
                    true
                );
                var clearRr = SegmentClear(
                    (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                    (rrX, ApproxPosSpaceY(car), rrZ),
                    car,
                    true
                );

                if (Nav.HasWallBounds)
                {
                    var rlxd = (double)rlX;
                    var rlzd = (double)rlZ;
                    var rrxd = (double)rrX;
                    var rrzd = (double)rrZ;
                    if (Math.Min(rlxd, (double)Nav.WallMinX) != (double)Nav.WallMinX)
                        clearRl = false;
                    if (Math.Max(rlxd, (double)Nav.WallMaxX) != (double)Nav.WallMaxX)
                        clearRl = false;
                    if (Math.Min(rlzd, (double)Nav.WallMinZ) != (double)Nav.WallMinZ)
                        clearRl = false;
                    if (Math.Max(rlzd, (double)Nav.WallMaxZ) != (double)Nav.WallMaxZ)
                        clearRl = false;
                    if (Math.Min(rrxd, (double)Nav.WallMinX) != (double)Nav.WallMinX)
                        clearRr = false;
                    if (Math.Max(rrxd, (double)Nav.WallMaxX) != (double)Nav.WallMaxX)
                        clearRr = false;
                    if (Math.Min(rrzd, (double)Nav.WallMinZ) != (double)Nav.WallMinZ)
                        clearRr = false;
                    if (Math.Max(rrzd, (double)Nav.WallMaxZ) != (double)Nav.WallMaxZ)
                        clearRr = false;
                }

                if (clearRl || clearRr)
                {
                    _hasRoute = false;
                    _reverseTicks = 40 + 40 * Math.Min(_stuckEpisodes, 4);
                    _reverseLeft = clearRr && !clearRl;
                    _status = NavigationStatus.Recovering;

                    return new NavigationDecision(
                        false,
                        true,
                        _reverseLeft,
                        !_reverseLeft,
                        false,
                        NavigationStatus.Recovering,
                        false,
                        false,
                        _gateMissed,
                        HasPowerRoute(car, intent)
                    );
                }

                if (_reverseTicks == -2)
                {
                    _hasRoute = false;
                    _reverseTicks = 40 + 40 * Math.Min(_stuckEpisodes, 4);
                    _reverseLeft = (_stuckEpisodes & 1) == 0;
                    _status = NavigationStatus.Recovering;

                    return new NavigationDecision(
                        false,
                        true,
                        _reverseLeft,
                        !_reverseLeft,
                        false,
                        NavigationStatus.Recovering,
                        false,
                        false,
                        _gateMissed,
                        HasPowerRoute(car, intent)
                    );
                }
            }
        }

        _reverseTicks = 0;

        if (Nav.HasWallBounds
            && (car.Position.X < Nav.WallMinX
                || car.Position.X > Nav.WallMaxX
                || car.Position.Z < Nav.WallMinZ
                || car.Position.Z > Nav.WallMaxZ))
        {
            var txO = Math.Clamp((double)car.Position.X, (double)Nav.MinX + 3000, (double)Nav.MaxX - 3000);
            var tzO = Math.Clamp((double)car.Position.Z, (double)Nav.MinZ + 3000, (double)Nav.MaxZ - 3000);
            var offO = AngleDiff(HeadingDeg(car), AimDegTo(car, (fix64)txO, (fix64)tzO));

            // Keep turning one way only while the way back is behind the car.
            if (!_contLatched || Math.Abs(offO) < 90)
            {
                _contLatched = true;
                _contLeft = offO > 0;
            }

            var turn = Math.Abs(offO) > 5;
            _status = NavigationStatus.Recovering;

            return new NavigationDecision(
                true,
                false,
                turn && _contLeft,
                turn && !_contLeft,
                false,
                NavigationStatus.Recovering,
                false,
                false,
                _gateMissed,
                HasPowerRoute(car, intent)
            );
        }

        _contLatched = false;

        if (_useOverride && DistXZ(car.Position.X, car.Position.Z, _overrideX, _overrideZ) < 2500)
        {
            _useOverride = false;
            _hasRoute = false;
        }

        if (_vSession is not null && !_vSession.Done)
        {
            _vSession.Advance(Nav.TakeProbeSteps(Math.Abs((double)car.CarPhysics.Speed) < 50 ? 48 : 16));
        }

        if (_vSession is { Done: true } doneSession)
        {
            _vSession = null;
            JumpCacheKey? sessionKey = _jumpActive ? NavigationProbe.JumpKey(_stage, car, _jumpLip, _jumpCandidate) : null;

            if (doneSession.Key == sessionKey)
            {
                if (doneSession.Result.Success)
                {
                    _jumpSpeedMax = doneSession.Result.Hi;
                    _jumpSpeedMin = doneSession.Result.Lo;
                    _jumpStunt = doneSession.Result.Stunt;
                    _jumpValidated = true;
                    _jumpBoost = doneSession.Result.Boost;
                    _jumpSustainBoost = doneSession.Result.SustainBoost;
                    _jumpAltitudeHold = doneSession.Result.Altitude != 0;
                    _jumpAltitude = doneSession.Result.Altitude;
                    _arcScratch.Clear();
                    foreach (var p in doneSession.Result.Arc)
                        _arcScratch.Add(p);
                }
                else if (_jumpActive)
                {
                    _jumpActive = false;
                    _planToLip = false;
                    _hasRoute = false;
                    _jumpBoost = false;
                    _jumpCooldown = 378;
                }
            }
        }

        var goalChanged = ChooseGoal(players, intent, car);

        if (DriveHoopRunUp(car) is { } runUp)
            return runUp;

        if (_goalKind == GoalKind.Gate && !intent.Wasting && grounded && !_recoverActive)
        {
            if (_climbGate != _goalIndex || _climbRevision != Nav.Revision)
                FindClimb();

            if (_climbLength > 0)
            {
                var x = (double)(_goalX - car.Position.X);
                var z = (double)(_goalZ - car.Position.Z);
                var along = x * _climbX + z * _climbZ;

                if (along > 0
                    && along < _climbLength + 1500
                    && Math.Abs(x * _climbZ - z * _climbX) < 2500
                    && (along > _climbFoot - 1500 || World.Ground - ApproxPosSpaceY(car) > 200))
                {
                    _climbing = true;

                    return LaneDrive(car, _goalX, _goalZ, _climbX, _climbZ, 145, NavigationStatus.Driving, _gateMissed, false);
                }
            }
        }

        if (car.CurrentCheckpoint != _buildingGate || car.TotalCheckpoint != _buildingTotal)
        {
            _buildingGate = car.CurrentCheckpoint;
            _buildingTotal = car.TotalCheckpoint;
            _buildingSince = 0;
        }

        if (_hasRoute && _route.Count > 0 && !_jumpActive && _goalKind != GoalKind.Point)
        {
            var segI = Math.Min(_progressSeg, _route.Count - 2);

            if (segI >= 0)
            {
                var sa = _route[segI];
                var sb = _route[segI + 1];
                var svx = (double)(sb.X - sa.X);
                var svz = (double)(sb.Z - sa.Z);
                var sl2 = svx * svx + svz * svz;
                var stt = sl2 > 0 ? Math.Clamp(
                    ((double)(car.Position.X - sa.X) * svx + (double)(car.Position.Z - sa.Z) * svz) / sl2,
                    0,
                    1
                ) : 0;
                var sdx = (double)car.Position.X - ((double)sa.X + svx * stt);
                var sdz = (double)car.Position.Z - ((double)sa.Z + svz * stt);

                if (sdx * sdx + sdz * sdz > 4000.0 * 4000.0)
                {
                    _hasRoute = false;
                    _sFinished = true;
                }
            }
            else if (DistXZ(car.Position.X, car.Position.Z, _route[^1].X, _route[^1].Z) > 4000)
            {
                _hasRoute = false;
                _sFinished = true;
            }
        }

        if (_unreachable && _unreachSince < 0)
            _unreachSince = _tick;
        if (!_unreachable && _hasRoute)
            _unreachSince = -1;

        if (goalChanged && car.TotalCheckpoint != _recoverCkpt)
        {
            _recoverActive = false;
            _recoveries = 0;
        }

        if (_recoverActive)
        {
            var dRec = DistXZ(car.Position.X, car.Position.Z, _recoverX, _recoverZ);

            if (dRec < 1500 || _tick >= _recoverUntil)
            {
                _recoverActive = false;
                _sFinished = true;
                _hasRoute = false;
                _unreachable = false;
            }
            else
            {
                _goalKind = GoalKind.Point;
                _goalX = _recoverX;
                _goalZ = _recoverZ;
                _goalY = _recoverY;
            }
        }

        if (_goalKind == GoalKind.Point && _goalIndex == -3)
        {
            var spH = Math.Abs((double)car.CarPhysics.Speed);
            _status = NavigationStatus.Driving;

            return new NavigationDecision(
                false,
                spH > 2,
                false,
                false,
                false,
                NavigationStatus.Driving,
                false,
                false,
                _gateMissed,
                HasPowerRoute(car, intent)
            );
        }

        if (_goalKind == GoalKind.Point && _goalIndex == -2 && _wasteRampActive)
        {
            var rwx = (double)(car.Position.X - _wasteLipX);
            var rwz = (double)(car.Position.Z - _wasteLipZ);
            var alongW = rwx * _wasteDirX + rwz * _wasteDirZ;
            var latW = Math.Abs(rwx * -_wasteDirZ + rwz * _wasteDirX);
            var dAppW = DistXZ(car.Position.X, car.Position.Z, _wasteApproachX, _wasteApproachZ);
            var nearApp = dAppW < 3000 || (alongW > -(_wasteApproachLen + 2500) && alongW < 2000 && latW < 1800);
            var rampHdg = Math.Atan2(_wasteDirZ, _wasteDirX) * 180 / Math.PI - 90;
            var aligned = Math.Abs(AngleDiff(HeadingDeg(car), rampHdg)) < 55;

            if (nearApp && alongW < 2000 && latW < 3000 && aligned)
            {
                var targetSpeedW = MaxSpeed(car);
                var launchDrive = LaneDrive(
                    car,
                    _wasteLipX,
                    _wasteLipZ,
                    _wasteDirX,
                    _wasteDirZ,
                    targetSpeedW,
                    NavigationStatus.Driving,
                    _gateMissed,
                    HasPowerRoute(car, intent)
                );
                _status = launchDrive.Status;

                return launchDrive;
            }
        }

        _stagingActive = false;
        _stgWpActive = false;

        if (!_hasRoute
            && _goalKind == GoalKind.Gate
            && _prefetchRoute is not null
            && _prefetchForTotal == car.TotalCheckpoint
            && _prefetchRevision
            == Nav
            .Revision)
        {
            var src = _prefetchRoute;
            _prefetchRoute = null;
            _routeCost = _prefetchCost;

            if (src.Count > 1)
            {
                var bestSeg = 0;
                var bestD = double.MaxValue;
                var bestT = 0.0;

                for (var i = 0; i < src.Count - 1; i++)
                {
                    var a = src[i];
                    var b = src[i + 1];
                    var vx = (double)(b.X - a.X);
                    var vz = (double)(b.Z - a.Z);
                    var wx = (double)(car.Position.X - a.X);
                    var wz = (double)(car.Position.Z - a.Z);
                    var len2 = vx * vx + vz * vz;
                    var t = len2 <= 0 ? 0 : Math.Clamp((wx * vx + wz * vz) / len2, 0, 1);
                    var dx = wx - vx * t;
                    var dz = wz - vz * t;
                    var d = dx * dx + dz * dz;

                    if (d < bestD)
                    {
                        bestD = d;
                        bestSeg = i;
                        bestT = t;
                    }
                }

                var segA = src[bestSeg];
                var segB = src[bestSeg + 1];
                var trimmed = new List<(fix64 X, fix64 Y, fix64 Z)>();
                for (var i = bestSeg; i < src.Count; i++)
                    trimmed.Add(src[i]);
                trimmed[0] = (segA.X + (fix64)(((double)(segB.X - segA.X)) * bestT), segA.Y
                              + (fix64)(((double)(segB.Y - segA.Y))
                                        * bestT), segA.Z
                              + (fix64)(((double)(segB.Z - segA.Z)) * bestT));
                _route = trimmed;
            }
            else
                _route = src;

            _hasRoute = true;
            _unreachable = false;
            _routeRevision = Nav.Revision;
            _progressSeg = 0;
        }

        if (_goalKind == GoalKind.Intercept
            && _goalIndex >= 0
            && _goalIndex < players.Count
            && players[_goalIndex].Car is { } interceptTarget
            && !interceptTarget.Wasted
            && DistXZ(car.Position.X, car.Position.Z, interceptTarget.Position.X, interceptTarget.Position.Z) < 14000
            && InterceptLineClear(car))
            return InterceptPursuit(car, _gateMissed, HasPowerRoute(car, intent), players);

        if (_goalKind == GoalKind.Point && _goalIndex == -4)
        {
            _status = NavigationStatus.Unreachable;

            return BrakeDecision(car, intent);
        }

        if (!grounded)
            return NavigationDecision.Neutral(NavigationStatus.Airborne);
        var onGateSupport = false;
        var elevatedGate = !_recoverActive
                           && _goalKind == GoalKind.Gate
                           && _stage.Checkpoints.Count > 0
                           && _goalIndex >= 0
                           && _goalIndex < _stage.Checkpoints.Count
                           && Math.Abs((double)_goalY - World.Ground) > 1200
                           && !intent.Wasting;
        var elevatedHoop = false;
        if (!_recoverActive
            && _goalKind == GoalKind.Hoop
            && _goalIndex >= 0
            && _goalIndex < _stage.FixHoops.Count
            && !intent.Wasting)
            elevatedHoop = Math.Abs((double)_goalY - (double)ApproxPosSpaceY(car)) > 600;

        if (elevatedGate || elevatedHoop)
        {
            if (elevatedGate
                && Nav.TryGetSupportNear(_goalX, _goalZ, _goalY, out var goalSup)
                && !goalSup.Blocked
                && Math.Abs((double)(goalSup.Y - _goalY)) <= 900
                && Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var curSup)
                && !curSup.Blocked
                && curSup.OwnerIndex == goalSup.OwnerIndex)
                onGateSupport = true;

            if (!onGateSupport && TryLaunchApproach(car, intent, out var approachDecision))
                return approachDecision;
        }


        if (_unreachable && !goalChanged && _routeRevision == Nav.Revision && _goalTotalCheckpoint == car.TotalCheckpoint)
        {
            if (_tick >= _retryTick)
                _unreachable = false;
        }

        if (!_jumpActive
            && _jumpCooldown <= 0
            && !intent.Wasting
            && _goalKind == GoalKind.Gate
            && Math.Abs((double)_goalY - World.Ground) > 100
            && Math.Abs((double)_goalY - World.Ground) <= 1200
            && TryCommitJump(car))
            _hasRoute = false;

        var leftCorridor = _goalKind != GoalKind.Point && LeftCorridor(car);

        if (!_hasRoute || goalChanged || _routeRevision != Nav.Revision || leftCorridor || !_sFinished)
        {
            if (!TryPlan(car, intent))
            {
                if (_hasRoute)
                {
                    _status = NavigationStatus.Driving;
                    _unreachable = false;
                }
                else if (_goalKind == GoalKind.Point
                         && _goalIndex == -2
                         && _wasteRampActive
                         && !_rechargeActive)
                {
                    // The chosen power ramp's run-up is not reachable from here; stop chasing it
                    // instead of sitting still, and let Classic choose a gate or a target.
                    _wasteRampActive = false;
                    _wasteRampTicks = 0;
                    _powerSeekBlockedUntil = _tick + 180;
                    _sFinished = true;
                    _unreachable = false;
                    _status = NavigationStatus.Driving;

                    return new NavigationDecision(
                        true,
                        false,
                        false,
                        false,
                        false,
                        NavigationStatus.Driving,
                        false,
                        false,
                        _gateMissed,
                        HasPowerRoute(car, intent)
                    );
                }
                else if (_goalKind == GoalKind.Intercept
                         && _goalIndex >= 0
                         && _goalIndex < players.Count
                         && players[_goalIndex].Car is { } fallbackTarget
                         && !fallbackTarget.Wasted)
                    return InterceptPursuit(car, _gateMissed, HasPowerRoute(car, intent), players);
                else if (_status == NavigationStatus.Building)
                {
                    _smoothBudget = 20000;
                    if (_buildingSince <= 0)
                        _buildingSince = _tick;

                    // Without a route to the ramp yet, the car only drives in the jump's direction, wherever its gate is.
                    if (_planToLip
                        && _jumpActive
                        && !_jumpAirborne
                        && _goalKind == GoalKind.Gate
                        && fix64.Abs(_goalY - World.Ground) <= 100
                        && _tick - _buildingSince > 45
                        && Math.Abs(AngleDiff(CourseDeg(car), AimDegTo(car, _goalX, _goalZ))) > 25
                        && DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) < 9000)
                    {
                        _jumpActive = _planToLip = _jumpBoost = false;
                        _hasRoute = false;
                        _sFinished = true;
                        _jumpCooldown = 378;
                        _buildingSince = 0;

                        return BrakeDecision(car, intent);
                    }

                    if (!_planToLip && !_recoverActive && !intent.Wasting && TryDriveClearApproach(car, out var approach))
                        return approach;

                    if (((_tick - _buildingSince > 1800) || (_planToLip && _jumpActive))
                        && (_goalKind == GoalKind.Gate
                            || (_goalKind == GoalKind.Point
                                && (_goalIndex == -5
                                    || _stagingActive)))
                        && _stage.Checkpoints.Count > 0)
                    {
                        var cntB = _stage.Checkpoints.Count;
                        var giB = _goalKind == GoalKind.Gate ? _goalIndex : Math.Min(car.CurrentCheckpoint, cntB - 1);
                        var prevB = _stage.Checkpoints[(giB - 1 + cntB) % cntB].Position;
                        var vxB = (double)(_goalX - prevB.X);
                        var vzB = (double)(_goalZ - prevB.Z);
                        var wxB = (double)(car.Position.X - prevB.X);
                        var wzB = (double)(car.Position.Z - prevB.Z);
                        var len2B = vxB * vxB + vzB * vzB;
                        var ttB = len2B <= 0 ? 0 : Math.Clamp((wxB * vxB + wzB * vzB) / len2B, 0, 1);
                        var aheadB = len2B > 0 ? Math.Min(1, ttB + 6000 / Math.Sqrt(len2B)) : ttB;
                        var txB = prevB.X + (fix64)(vxB * aheadB);
                        var tzB = prevB.Z + (fix64)(vzB * aheadB);

                        if (_planToLip && _jumpActive && !_entryActive)
                        {
                            var jdxB = (double)(_jumpLanding.X - _jumpLip.X);
                            var jdzB = (double)(_jumpLanding.Z - _jumpLip.Z);
                            var jlB = Math.Sqrt(jdxB * jdxB + jdzB * jdzB);

                            if (jlB > 1)
                            {
                                var fxB = jdxB / jlB;
                                var fzB = jdzB / jlB;
                                var latB2 = (double)(car.Position.X - _jumpLip.X) * fzB
                                            - (double)(car.Position.Z - _jumpLip.Z)
                                            * fxB;
                                txB = car.Position.X + (fix64)((fxB - fzB * (latB2 / 12000)) * 2000);
                                tzB = car.Position.Z + (fix64)((fzB + fxB * (latB2 / 12000)) * 2000);
                            }
                        }

                        if (!(_planToLip && _jumpActive)
                            && !SegmentClear(
                                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                                (txB, ApproxPosSpaceY(car), tzB),
                                car,
                                true
                            ))
                        {
                            var hdgB = HeadingDeg(car);
                            var radPb = (hdgB - 45) * Math.PI / 180;
                            var radMb = (hdgB + 45) * Math.PI / 180;
                            var pxLB = car.Position.X + (fix64)(-Math.Sin(radPb) * 1800);
                            var pzLB = car.Position.Z + (fix64)(Math.Cos(radPb) * 1800);
                            var pxRB = car.Position.X + (fix64)(-Math.Sin(radMb) * 1800);
                            var pzRB = car.Position.Z + (fix64)(Math.Cos(radMb) * 1800);
                            var clearLb = SegmentClear(
                                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                                (pxLB, ApproxPosSpaceY(car), pzLB),
                                car,
                                true
                            );
                            var clearRb = SegmentClear(
                                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                                (pxRB, ApproxPosSpaceY(car), pzRB),
                                car,
                                true
                            );

                            if (clearLb || clearRb)
                            {
                                var aimB = AimDegTo(car, txB, tzB);
                                var useLb = clearLb && !clearRb
                                            || (!(clearRb && !clearLb)
                                                && Math.Abs(
                                                    AngleDiff(aimB, hdgB - 45)
                                                )
                                                < Math.Abs(
                                                    AngleDiff(
                                                        aimB,
                                                        hdgB + 45
                                                    )
                                                ));
                                txB = useLb ? pxLB : pxRB;
                                tzB = useLb ? pzLB : pzRB;
                            }
                        }

                        var offB = AngleDiff(HeadingDeg(car), AimDegTo(car, txB, tzB));
                        var spdB = Math.Abs((double)car.CarPhysics.Speed);

                        return new NavigationDecision(
                            true,
                            (Math.Abs(offB) > 110 && spdB > 300) || (_planToLip && _jumpValidated && spdB > _jumpSpeedMax * 1.03),
                            offB > 3,
                            offB < -3,
                            false,
                            NavigationStatus.Building,
                            false,
                            false,
                            _gateMissed,
                            HasPowerRoute(car, intent)
                        );
                    }

                    return BrakeDecision(car, intent);
                }

                return BrakeDecision(car, intent);
            }
        }

        var decision = FollowRoute(players, car, intent);

        return decision;
    }

    private bool _approachLeadActive;
    private fix64 _approachLeadX, _approachLeadZ;
    private string _joinKey = "";
    private bool _joinLineActive;
    private bool _joinStageValid;
    private fix64 _joinStageX, _joinStageZ;
    private bool _joinPrepared;
    private bool _wasteRampActive;
    private int _wasteRampTicks;
    private int _powerSeekBlockedUntil;
    private bool _rechargeActive;
    private bool _launchHoldActive;
    private fix64 _launchHoldX, _launchHoldZ;
    private bool _joinPlanActive;
    private bool _joinViaGateRoute;
    private int _joinPlanGate = -1, _joinPlanCkpt = -1;
    private (fix64 X, fix64 Y, fix64 Z) _joinPlanLip;
    private LaunchCandidate _joinPlanLand;
    private AirLinkResult? _joinPlanRes;

    private void SetLaunchHold(BackendCar car, fix64 x, fix64 z)
    {
        _goalKind = GoalKind.Point;
        _goalIndex = -5;
        _goalX = x;
        _goalZ = z;
        var holdY = ApproxPosSpaceY(car);
        if (Nav.TryGetSupportNear(x, z, holdY, out var holdSup) && !holdSup.Blocked)
            holdY = holdSup.Y;
        else if (Nav.TryGetSupportNear(x, z, (fix64)World.Ground, out holdSup) && !holdSup.Blocked)
            holdY = holdSup.Y;
        _goalY = holdY;
        _stagingActive = true;

        if (!_launchHoldActive || fix64.Abs(_launchHoldX - x) > 4000 || fix64.Abs(_launchHoldZ - z) > 4000)
        {
            _launchHoldActive = true;
            _launchHoldX = x;
            _launchHoldZ = z;
            _hasRoute = false;
            _sFinished = true;
            _unreachable = false;
        }
    }

    private int _rechargeTicks, _rechargeAirTicks, _rechargeCheckpoint;
    private bool _rechargeArrived;

    private int _wallExitUntil, _wallExitGate, _slowSince;
    private fix64 _wallExitX, _wallExitZ;

    private void SteerPastWall(BackendCar car, ref fix64 tx, ref fix64 tz)
    {
        var x = car.Position.X;
        var z = car.Position.Z;

        if (_tick < _wallExitUntil && _wallExitGate == car.TotalCheckpoint)
        {
            if (DistXZ(x, z, _wallExitX, _wallExitZ) > 500)
            {
                tx = _wallExitX;
                tz = _wallExitZ;

                return;
            }

            _wallExitUntil = 0;
        }

        var y = ApproxPosSpaceY(car);

        if (_tick - _slowSince < 60 || fix64.Abs(y - World.Ground) > 100)
            return;
        var length = DistXZ(x, z, _goalX, _goalZ);

        if (length < 1500)
            return;

        var dx = (double)(_goalX - x) / length;
        var dz = (double)(_goalZ - z) / length;
        bool Blocked(double side) => Nav.IsLaunchRampWall(x + (fix64)(dz * side), y, z - (fix64)(dx * side));

        // A wheel pinned against a ramp side cannot turn through it to the centreline.
        var left = Blocked(-250);

        if (left == Blocked(250))
            return;
        var offset = left ? 1000 : -1000;
        var ax = x + (fix64)(dx * 2500 + dz * offset);
        var az = z + (fix64)(dz * 2500 - dx * offset);

        if (SegmentClear((x, y, z), (ax, y, az), car, probeUncached: true))
        {
            tx = _wallExitX = ax;
            tz = _wallExitZ = az;
            _wallExitGate = car.TotalCheckpoint;
            _wallExitUntil = _tick + 100;
        }
    }

    private double UpriseGateCap(BackendCar car)
    {
        if (_goalKind != GoalKind.Gate || _goalY < World.Ground - 100)
            return double.MaxValue;

        if (_upriseRevision != Nav.Revision)
        {
            _upriseRevision = Nav.Revision;
            _uprisePoints.Clear();

            foreach (var p in _stage.Pieces)
            {
                if (p is StageObject so
                    && so.Kind == AiNodeKind.Ramp
                    && so.Rad.FileName.Contains("sofframp", StringComparison.OrdinalIgnoreCase))
                    _uprisePoints.Add(((double)so.Position.X, (double)so.Position.Z));
            }
        }

        if (_uprisePoints.Count == 0)
            return double.MaxValue;

        var dx = (double)(_goalX - car.Position.X);
        var dz = (double)(_goalZ - car.Position.Z);
        var len = Math.Sqrt(dx * dx + dz * dz);

        if (len < 200 || len > 8000)
            return double.MaxValue;

        var ux = dx / len;
        var uz = dz / len;
        var cap = double.MaxValue;

        foreach (var (px, pz) in _uprisePoints)
        {
            var rx = px - (double)car.Position.X;
            var rz = pz - (double)car.Position.Z;
            var along = rx * ux + rz * uz;
            var lateral = Math.Abs(rx * uz - rz * ux);

            if (along > 0
                && along < len
                && lateral < 1000
                && len - along < 4500)
                cap = Math.Min(cap, MaxSpeed(car) * 0.65);
        }

        return cap;
    }

    // The ground route often bends around a ramp's side walls. Join its centreline
    // before that bend, without changing the race goal to a point behind the car.
    private bool AimThroughRamp(BackendCar car, double look, ref fix64 tx, ref fix64 tz)
    {
        if (_gateMissed
            || _jumpCooldown > 0
            || _chosenCkpt != car.TotalCheckpoint
            || Nav.LaunchCandidates is not { } ramps
            || Nav.LaunchRevision != Nav.Revision)
            return false;

        var gx = (double)(_goalX - car.Position.X);
        var gz = (double)(_goalZ - car.Position.Z);
        var length = Math.Sqrt(gx * gx + gz * gz);

        if (length <= look)
            return false;
        gx /= length;
        gz /= length;

        var nearest = Math.Min(length, Math.Max(look * 4, _rampStyle == NavigationRampStyle.Approach ? 10000 : 6000));
        var selected = false;

        foreach (var ramp in ramps)
        {
            var rx = (double)(ramp.Lip.X - car.Position.X);
            var rz = (double)(ramp.Lip.Z - car.Position.Z);
            var dx = (double)ramp.DX;
            var dz = (double)ramp.DZ;
            var ahead = rx * dx + rz * dz;

            if (ahead <= 0 || ahead >= nearest || length - ahead < look || dx * gx + dz * gz < 0.9)
                continue;
            var lateral = rx * dz - rz * dx;

            if (Math.Abs(lateral) > Math.Min(1500, ahead * 0.25 + car.MaxRadius))
                continue;
            if (_stage.Pieces[ramp.OwnerIndex] is not StageObject piece || piece.IsDestroyed)
                continue;
            var risesToGate = _goalY < World.Ground - 100 && ramp.Point.Y <= _goalY + 100;

            if (LaunchesOverGate(ramp))
                continue;

            if (!risesToGate && _rampStyle == NavigationRampStyle.Avoid)
                continue;

            if (!risesToGate
                && _rampStyle < NavigationRampStyle.Take
                && piece.Kind != AiNodeKind.Ramp
                && (car.CarPhysics.Power >= 75
                    || DistXZ(ramp.Lip.X, ramp.Lip.Z, ramp.Point.X, ramp.Point.Z) < 2500))
                continue;
            var onRamp = Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var support)
                         && support.OwnerIndex == ramp.OwnerIndex;

            if (!onRamp
                && (Math.Abs((double)(piece.Position.Y - ApproxPosSpaceY(car))) > 600
                    || Math.Abs(AngleDiff(CourseDeg(car), Math.Atan2(dz, dx) * 180 / Math.PI - 90)) > 35))
                continue;

            var aimX = car.Position.X + (fix64)(dx * look + dz * lateral);
            var aimZ = car.Position.Z + (fix64)(dz * look - dx * lateral);

            if (!onRamp
                && !SegmentClear(
                    (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                    (aimX, ApproxPosSpaceY(car), aimZ),
                    car,
                    probeUncached: true
                ))
                continue;
            nearest = ahead;
            tx = aimX;
            tz = aimZ;
            selected = true;
        }

        return selected;
    }

    // The approach point is the start of the run-up; a point further back gives the route a direction to arrive from.
    private (fix64 X, fix64 Z) RechargeLineUpPoint(BackendCar car)
    {
        var want = Math.Max(1200.0, car.MaxRadius * 2.0);
        var nearY = Nav.TryGetSupportNear(_wasteApproachX, _wasteApproachZ, World.Ground, out var appSupport)
            ? appSupport.Y
            : World.Ground;
        fix64 bestX = _wasteApproachX, bestZ = _wasteApproachZ;

        for (var d = 50.0; d <= want; d += 50.0)
        {
            var x = _wasteApproachX - (fix64)(_wasteDirX * d);
            var z = _wasteApproachZ - (fix64)(_wasteDirZ * d);

            if (x < Nav.MinX || x > Nav.MaxX || z < Nav.MinZ || z > Nav.MaxZ)
                break;
            var ok = false;

            foreach (var s in Nav.ProbeSupportsAt(x, z))
            {
                if (!s.Blocked && fix64.Abs(s.Y - nearY) <= 300)
                {
                    ok = true;

                    break;
                }
            }

            if (!ok)
                break;
            bestX = x;
            bestZ = z;
        }

        return (bestX, bestZ);
    }

    private fix64 _wasteApproachX, _wasteApproachZ, _wasteLipX, _wasteLipZ;
    private readonly List<(fix64 X, fix64 Z, int Until)> _badRechargeRamps = [];
    private double _wasteDirX, _wasteDirZ, _wasteApproachLen;
    private bool _leadCapActive;
    private fix64 _leadCapX, _leadCapZ;
    private double _leadCapSpeed, _leadCapRadius;

    private bool StageRechargeFor(BackendCar car, (fix64 X, fix64 Y, fix64 Z) lip, LaunchCandidate landing)
    {
        var dl = Math.Sqrt((double)landing.DX * (double)landing.DX + (double)landing.DZ * (double)landing.DZ);

        if (dl < 1e-6)
            return false;
        var dx = (double)landing.DX / dl;
        var dz = (double)landing.DZ / dl;
        var prof = NavigationProbe.ProfileFor(car);
        var speed = Math.Max(80.0, MaxSpeed(car) * 0.8);
        var runUp = Math.Clamp(prof.DispPerStat * speed * speed / (2 * Math.Max(prof.AccelStatPerTick, 0.001)), 1500.0, 8000.0);
        var axd = (double)lip.X - dx * runUp;
        var azd = (double)lip.Z - dz * runUp;

        if (axd < (double)Nav.MinX + 300
            || axd > (double)Nav.MaxX - 300
            || azd < (double)Nav.MinZ + 300
            || azd
            > (double)Nav.MaxZ
            - 300)
            return false;
        var appX = (fix64)axd;
        var appZ = (fix64)azd;

        if (!Nav.TryGetSupportNear(appX, appZ, ApproxPosSpaceY(car), out var asup) || asup.Blocked)
        {
            if (!Nav.TryGetSupportNear(appX, appZ, (fix64)World.Ground, out asup) || asup.Blocked)
                return false;
        }

        var wasActive = _rechargeActive;
        var oldAx = _wasteApproachX;
        var oldAz = _wasteApproachZ;
        _wasteRampActive = true;
        _wasteLipX = lip.X;
        _wasteLipZ = lip.Z;
        _wasteApproachX = appX;
        _wasteApproachZ = appZ;
        _wasteDirX = dx;
        _wasteDirZ = dz;
        _wasteApproachLen = runUp;
        _rechargeActive = true;
        _rechargeCheckpoint = car.TotalCheckpoint;
        _rechargeTicks = 0;
        _rechargeAirTicks = 0;
        _rechargeArrived = false;

        if (!wasActive || fix64.Abs(oldAx - appX) > 1500 || fix64.Abs(oldAz - appZ) > 1500)
        {
            _hasRoute = false;
            _sFinished = true;
        }

        _unreachable = false;

        return true;
    }

    private bool ActivateRecharge(
        BackendCar car,
        bool requireBehind = false,
        double maxDist = 30000,
        bool hasExclude = false,
        fix64 excludeLipX = default,
        fix64 excludeLipZ = default
    )
    {
        if (!TryChooseWastingLaunch(
            car,
            out var lip,
            out var landing,
            out _,
            out _,
            out _,
            out _,
            out _,
            requireBehind,
            maxDist,
            hasExclude,
            excludeLipX,
            excludeLipZ
        ))
            return false;

        return StageRechargeFor(car, lip, landing);
    }

    private bool TryChooseWastingLaunch(
        BackendCar car,
        out (fix64 X, fix64 Y, fix64 Z) lip,
        out LaunchCandidate landing,
        out fix64 approachX,
        out fix64 approachZ,
        out double dirX,
        out double dirZ,
        out double approachLen,
        bool requireBehind = true,
        double maxDist = 30000,
        bool hasExclude = false,
        fix64 excludeLipX = default,
        fix64 excludeLipZ = default
    )
    {
        lip = default;
        landing = default;
        approachX = default;
        approachZ = default;
        dirX = 0;
        dirZ = 1;
        approachLen = 0;
        var prof = NavigationProbe.ProfileFor(car);
        var speed = Math.Max(80.0, MaxSpeed(car) * 0.8);
        var runUp = Math.Clamp(prof.DispPerStat * speed * speed / (2 * Math.Max(prof.AccelStatPerTick, 0.001)), 1500.0, 8000.0);
        var bestScore = double.MaxValue;
        var hdgW = HeadingDeg(car) * Math.PI / 180;
        var fwdWx = -Math.Sin(hdgW);
        var fwdWz = Math.Cos(hdgW);

        var launches = Nav.ComputeLaunchCandidates();

        foreach (var (_, index) in FindLaunchCandidates(car, maxDist, !requireBehind))
        {
            var candLand = launches[index];
            var candLip = candLand.Lip;
            var badRamp = false;

            for (var i = 0; i < _badRechargeRamps.Count; i++)
            {
                var b = _badRechargeRamps[i];

                if (b.Until > _tick && fix64.Abs(b.X - candLip.X) < 500 && fix64.Abs(b.Z - candLip.Z) < 500)
                {
                    badRamp = true;

                    break;
                }
            }

            if (badRamp)
                continue;
            if (hasExclude
                && fix64.Abs(candLip.X - excludeLipX) < 500
                && fix64.Abs(candLip.Z - excludeLipZ) < 500)
                continue;
            var dl = Math.Sqrt((double)candLand.DX * (double)candLand.DX + (double)candLand.DZ * (double)candLand.DZ);

            if (dl < 1e-6)
                continue;
            var dx = (double)candLand.DX / dl;
            var dz = (double)candLand.DZ / dl;
            var landDist = DistXZ(candLip.X, candLip.Z, candLand.Point.X, candLand.Point.Z);

            if (landDist < 2500)
                continue;
            var alongL = ((double)(car.Position.X - candLip.X)) * dx + ((double)(car.Position.Z - candLip.Z)) * dz;

            if (requireBehind && alongL > -400)
                continue;
            var axd = (double)candLip.X - dx * runUp;
            var azd = (double)candLip.Z - dz * runUp;

            if (axd < (double)Nav.MinX + 300
                || axd > (double)Nav.MaxX - 300
                || azd < (double)Nav.MinZ + 300
                || azd
                > (double)Nav
                .MaxZ
                - 300)
                continue;
            var axf = (fix64)axd;
            var azf = (fix64)azd;

            if (!Nav.TryGetSupportNear(axf, azf, ApproxPosSpaceY(car), out var asup) || asup.Blocked)
            {
                if (!Nav.TryGetSupportNear(axf, azf, (fix64)World.Ground, out asup) || asup.Blocked)
                    continue;
            }

            var rampAlign = dx * fwdWx + dz * fwdWz;
            var toApproachX = axd - (double)car.Position.X;
            var toApproachZ = azd - (double)car.Position.Z;
            var approachAlign = toApproachX * fwdWx + toApproachZ * fwdWz;
            var routePenalty = 0.0;

            if (_goalKind is GoalKind.Gate or GoalKind.Hoop)
            {
                var gdx = (double)(_goalX - car.Position.X);
                var gdz = (double)(_goalZ - car.Position.Z);
                var gdLen = Math.Sqrt(gdx * gdx + gdz * gdz);

                if (gdLen > 1000)
                {
                    var alongG = (toApproachX * gdx + toApproachZ * gdz) / gdLen;
                    var lateralG = Math.Abs(toApproachX * gdz - toApproachZ * gdx) / gdLen;
                    routePenalty = lateralG * 0.8 + (alongG < -500 ? 8000.0 : 0);
                }
            }

            var score = DistXZ(car.Position.X, car.Position.Z, axf, azf)
                        + 0.25 * DistXZ(car.Position.X, car.Position.Z, candLip.X, candLip.Z)
                        + (rampAlign < 0.2 ? (0.2 - rampAlign) * 9000.0 : 0)
                        + (approachAlign < 0 ? Math.Min(6000.0, -approachAlign * 0.4) : 0)
                        + routePenalty;

            if (score >= bestScore)
                continue;
            bestScore = score;
            lip = candLip;
            landing = candLand;
            approachX = axf;
            approachZ = azf;
            dirX = dx;
            dirZ = dz;
            approachLen = runUp;
        }

        return bestScore < double.MaxValue;
    }

    private double PickProbePower(
        BackendCar car,
        (fix64 X, fix64 Y, fix64 Z) lip,
        LaunchCandidate landing,
        double livePower,
        out bool allFailed,
        double reserve = 10
    )
    {
        allFailed = false;
        var pref = NavigationProbe.ProbePowerAt(livePower, reserve);
        var maxB = NavigationProbe.ProbePowerAt(livePower, 0);

        for (var p = pref; p <= maxB + 0.01; p += 5)
        {
            var key = NavigationProbe.JumpKey(_stage, car, lip, landing, p);

            if (NavigationProbe.TryGetCachedJump(_stage, key, out var cached))
            {
                if (cached.Success)
                    return p;

                continue;
            }

            return p;
        }

        allFailed = true;

        return maxB;
    }

    private NavigationDecision? LaneStopAt(
        BackendCar car,
        fix64 ax,
        fix64 az,
        double dirX,
        double dirZ,
        double maxSpeed,
        double stopOffset,
        NavigationStatus status,
        bool gateMissed,
        bool hasPower
    )
    {
        var rx = (double)(car.Position.X - ax);
        var rz = (double)(car.Position.Z - az);
        var along = rx * dirX + rz * dirZ;
        var lat = rx * -dirZ + rz * dirX;
        var dist = Math.Sqrt(rx * rx + rz * rz);

        if (dist > 3000)
            return null;
        var sp = Math.Abs((double)car.CarPhysics.Speed);
        var profS = NavigationProbe.ProfileFor(car);
        var stopFactor = 2 * Math.Max(profS.BrakeDecelStatPerTick, 0.001) / Math.Max(profS.DispPerStat, 0.001);
        var remaining = Math.Max(0.0, -along - stopOffset);
        var desired = remaining <= 0 ? 0.0 : Math.Min(maxSpeed, 0.35 * Math.Sqrt(stopFactor * remaining));
        if (Math.Abs(lat) > 60 && desired < 4)
            desired = 4;
        var look = Math.Clamp(sp * profS.DispPerStat * 40.0, 500.0, 1200.0);
        var aimAlong = along + look;
        var aimX = (double)ax + dirX * aimAlong;
        var aimZ = (double)az + dirZ * aimAlong;
        var aim = Math.Atan2(aimZ - (double)car.Position.Z, aimX - (double)car.Position.X) * 180 / Math.PI - 90;
        var off = AngleDiff(HeadingDeg(car), aim);
        var left = off > 1.5;
        var right = off < -1.5;
        var hold = desired <= 0.01;
        var handb = hold || (Math.Abs(off) > 60 && sp > 8);
        var brake = !hold && sp > desired + 0.8 && sp > 0.8;
        _targetSpeedNow = desired;
        _status = status;

        return new NavigationDecision(sp < desired, brake, left, right, handb, status, false, false, gateMissed, hasPower);
    }

    private int _climbGate = -1;
    private long _climbRevision = -1;
    private double _climbX, _climbZ, _climbLength, _climbFoot;

    // Trace backwards from the deck so a road underneath cannot steal the approach.
    private void FindClimb()
    {
        _climbGate = _goalIndex;
        _climbRevision = Nav.Revision;
        _climbLength = 0;

        if (World.Ground - _goalY < 1200 || _stage.Checkpoints.Count < 2)
            return;
        var prev = _stage.Checkpoints[(_goalIndex + _stage.Checkpoints.Count - 1) % _stage.Checkpoints.Count].Position;
        var length = DistXZ(prev.X, prev.Z, _goalX, _goalZ);

        if (length is < 3000 or > 60000 || fix64.Abs(prev.Y - World.Ground) > 400)
            return;
        _climbX = (double)(_goalX - prev.X) / length;
        _climbZ = (double)(_goalZ - prev.Z) / length;
        var y = _goalY;

        for (var d = 0; d < length; d += StageNavigation.CellSize)
        {
            if (!Nav.TryGetSupportNear(_goalX - (fix64)(_climbX * d), _goalZ - (fix64)(_climbZ * d), y, out var s)
                || fix64.Abs(s.Y - y) > (d == 0 ? 500 : 150)
                || s.HazardPerSec > 0
                || s.Bumpy)
                return;
            y = s.Y;

            if (fix64.Abs(y - World.Ground) < 100)
            {
                _climbFoot = d;
                _climbLength = length;

                return;
            }
        }
    }

    private NavigationDecision LaneDrive(
        BackendCar car,
        fix64 ax,
        fix64 az,
        double dirX,
        double dirZ,
        double targetSpeed,
        NavigationStatus status,
        bool gateMissed,
        bool hasPower
    )
    {
        var rx = (double)(car.Position.X - ax);
        var rz = (double)(car.Position.Z - az);
        var along = rx * dirX + rz * dirZ;
        var sp = Math.Abs((double)car.CarPhysics.Speed);
        var profS = NavigationProbe.ProfileFor(car);
        var look = Math.Clamp(Math.Max(sp, targetSpeed) * profS.DispPerStat * 25.0, 600.0, 1400.0);
        var aimAlong = along + look;
        var aimX = (double)ax + dirX * aimAlong;
        var aimZ = (double)az + dirZ * aimAlong;
        var aim = Math.Atan2(aimZ - (double)car.Position.Z, aimX - (double)car.Position.X) * 180 / Math.PI - 90;
        var off = AngleDiff(HeadingDeg(car), aim);
        var maxWheel = Math.Max(1.0, (double)car.Stats.TurnRadius);
        var steerDelta = Math.Clamp(off * 0.9, -maxWheel, maxWheel) - (double)car.TurningWheelAngle.Xz.Degrees;
        var onRamp = OnLaunchRamp(car);
        var left = !onRamp && steerDelta > 0.25;
        var right = !onRamp && steerDelta < -0.25;
        var handb = Math.Abs(off) > 55 && sp > 12;
        var brake = sp > targetSpeed * 1.12 && sp > 2;
        _targetSpeedNow = targetSpeed;
        _status = status;

        return new NavigationDecision(sp < targetSpeed, brake, left, right, handb, status, false, false, gateMissed, hasPower);
    }

    // Steering on a ramp face scrubs ~25 speed each time the wheel moves back, so a lined-up car leaves it alone.
    private bool OnLaunchRamp(BackendCar car)
    {
        if (!_jumpActive || !_planToLip)
            return false;
        var dl = Math.Sqrt(
            (double)_jumpCandidate.DX * (double)_jumpCandidate.DX + (double)_jumpCandidate.DZ * (double)_jumpCandidate.DZ
        );

        if (dl < 1e-6)
            return false;
        var lateral = ((double)(car.Position.X - _jumpLip.X) * (double)_jumpCandidate.DZ
                       - (double)(car.Position.Z - _jumpLip.Z) * (double)_jumpCandidate.DX)
                      / dl;

        return Math.Abs(lateral) < car.MaxRadius
               && Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var support)
               && support.OwnerIndex == _jumpCandidate.OwnerIndex;
    }

    private f64Vector3 _stepFrom;
    private double _stepX, _stepY, _stepZ;
    private bool _overBarrier, _bouncing;
    private double _barrierX, _barrierZ, _barrierDx, _barrierDz, _barrierTop;

    // Fall per tick squared in free flight.
    private const double Gravity = 0.8;

    // Null when the flight needs no help; otherwise whether to hold aerial bounce on this tick.
    private bool? FallsShortOfBarrier(BackendCar car, NavigationIntent intent)
    {
        if (_airborneTicks == 1)
        {
            _bouncing = false;
            _overBarrier = _goalKind == GoalKind.Gate
                           && intent.AllowStunt
                           && !intent.Wasting
                           && !_recoverActive
                           && FindBarrierAhead(car);
        }

        if (!_overBarrier)
            return null;
        var left = (_barrierX - (double)car.Position.X) * _barrierDx + (_barrierZ - (double)car.Position.Z) * _barrierDz;
        var height = _barrierTop - (double)car.Position.Y;
        var speed = _stepX * _barrierDx + _stepZ * _barrierDz;
        var fall = _stepY * _stepY + 2 * Gravity * height;
        var reach = fall <= 0 ? 0 : speed * (-_stepY + Math.Sqrt(fall)) / Gravity;
        var lift = left > 0 && reach < left;
        _bouncing |= lift;

        return _bouncing ? lift : null;
    }

    // The far side of the last barrier under the flight, if the route carries on beyond it.
    private bool FindBarrierAhead(BackendCar car)
    {
        var speed = Math.Sqrt(_stepX * _stepX + _stepZ * _stepZ);

        if (speed < 10 || _stepY > -10)
            return false;
        _barrierDx = _stepX / speed;
        _barrierDz = _stepZ / speed;
        double px = (double)car.Position.X, pz = (double)car.Position.Z;
        var far = 0.0;
        // Barrier walls stand far higher than they look, so their height is probed. Y grows downward.
        _barrierTop = World.Ground;

        for (var d = 500.0; d < 10000; d += StageNavigation.CellSize / 2)
        {
            var blocked = false;
            var open = false;

            foreach (var support in Nav.ProbeSupportsAt((fix64)(px + _barrierDx * d), (fix64)(pz + _barrierDz * d)))
            {
                if (fix64.Abs(support.Y - World.Ground) > 100)
                    continue;
                blocked |= support.Blocked;
                open |= !support.Blocked;
            }

            if (!blocked || open)
                continue;
            far = d;
            while (_barrierTop > -3000
                   && Nav.IsBlockedAt((fix64)(px + _barrierDx * d), (fix64)_barrierTop, (fix64)(pz + _barrierDz * d)))
                _barrierTop -= 100;
        }

        _barrierTop -= 100;

        if (far <= 0)
            return false;

        for (var i = _progressSeg; i < _route.Count; i++)
        {
            double rx = (double)_route[i].X - px, rz = (double)_route[i].Z - pz;
            var ahead = rx * _barrierDx + rz * _barrierDz;

            if (Math.Abs(rx * _barrierDz - rz * _barrierDx) > 1000 + Math.Max(ahead, 0) * 0.2)
                return false;

            if (ahead <= far)
                continue;
            _barrierX = px + _barrierDx * (far + 300);
            _barrierZ = pz + _barrierDz * (far + 300);

            return true;
        }

        return false;
    }

    // Any ramp the route runs over: true while the car's present line still leaves over the lip.
    private bool LeavesOverLip(BackendCar car)
    {
        if (Nav.LaunchCandidates is not { } ramps
            || Nav.LaunchRevision != Nav.Revision
            || !Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var support)
            || support.OwnerIndex < 0
            || World.Ground - support.Y < 50)
            return false;
        var course = (CourseDeg(car) + 90) * Math.PI / 180;
        double cx = Math.Cos(course), cz = Math.Sin(course);

        foreach (var ramp in ramps)
        {
            if (ramp.OwnerIndex != support.OwnerIndex)
                continue;
            double dx = (double)ramp.DX, dz = (double)ramp.DZ;
            var facing = cx * dx + cz * dz;
            var rx = (double)(ramp.Lip.X - car.Position.X);
            var rz = (double)(ramp.Lip.Z - car.Position.Z);
            var ahead = rx * dx + rz * dz;

            if (facing < 0.995 || ahead <= 0)
                continue;
            var atLip = rx * dz - rz * dx - (cx * dz - cz * dx) / facing * ahead;

            if (Math.Abs(atLip) < 400)
                return true;
        }

        return false;
    }

    private NavigationDecision? StopAtPoint(
        BackendCar car,
        fix64 tx,
        fix64 tz,
        double maxSpeed,
        NavigationStatus status,
        bool gateMissed,
        bool hasPower
    )
    {
        var dx = (double)(tx - car.Position.X);
        var dz = (double)(tz - car.Position.Z);
        var dist = Math.Sqrt(dx * dx + dz * dz);

        if (dist > 2500)
            return null;
        var sp = Math.Abs((double)car.CarPhysics.Speed);
        var profS = NavigationProbe.ProfileFor(car);
        var stopFactor = 2 * Math.Max(profS.BrakeDecelStatPerTick, 0.001) / Math.Max(profS.DispPerStat, 0.001);
        var desired = dist <= 35 ? 0.0 : Math.Min(maxSpeed, 0.22 * Math.Sqrt(stopFactor * (dist - 35)));
        var off = AngleDiff(HeadingDeg(car), AimDegTo(car, tx, tz));
        var left = off > 1.5;
        var right = off < -1.5;
        var handb = Math.Abs(off) > 45 && sp > 10;
        var brake = sp > desired + 0.8 && sp > 0.8;
        _targetSpeedNow = desired;
        _status = status;

        return new NavigationDecision(sp < desired, brake, left, right, handb, status, false, false, gateMissed, hasPower);
    }

    private long _launchRevision;

    private double _lastYaw;
    private int _wedgedTicks, _roundPostUntil;
    private int _lastDamage, _hitTick = -10000, _damagedTick = -10000;
    private bool _besideGate;

    // Off the racing line because something hit the car, or it hit something, not by its own choice.
    private bool KnockedAbout => _tick - _damagedTick < 900;

    private int _overshotGate = -1, _overshotUntil;
    private bool _gateArmed;
    private int _armedGateTotal = -1;
    private double _armedMin;
    private int _wrongSideTicks, _wrongSideUntil;

    /// <summary>The car went past its gate beside the opening and is still coming back for it.</summary>
    [PluginVisible]
    public bool Overshot => _tick < _overshotUntil;

    private void TrackOvershoot(BackendCar car, NavigationIntent intent)
    {
        if (_overshotGate != car.TotalCheckpoint)
        {
            _overshotGate = car.TotalCheckpoint;
            _overshotUntil = 0;
            _besideGate = false;
            _wedgedTicks = _roundPostUntil = 0;
        }

        if (intent.Wasting || intent.DestinationId != 0 || car.CurrentCheckpoint >= (uint)_stage.Checkpoints.Count)
        {
            _gateArmed = false;

            return;
        }

        var gate = _stage.Checkpoints[car.CurrentCheckpoint];

        if (fix64.Abs(gate.Position.Y - World.Ground) > 100)
        {
            _gateArmed = false;

            return;
        }

        var bounds = gate.OriginalPlacement.CustomTriggerBounds ?? StageTriggerBounds.CheckpointDefault;
        var yaw = (double)gate.Rotation.Xz.Degrees * Math.PI / 180;
        var dx = (double)(car.Position.X - gate.Position.X);
        var dz = (double)(car.Position.Z - gate.Position.Z);
        var distance = Math.Sqrt(dx * dx + dz * dz);
        var lateral = Math.Abs(dx * Math.Cos(yaw) + dz * Math.Sin(yaw));

        if (distance < 4000 && lateral < bounds.Width * 0.5 + 700)
            _besideGate = true;

        if (_armedGateTotal != car.TotalCheckpoint)
        {
            _armedGateTotal = car.TotalCheckpoint;
            _gateArmed = false;
        }

        var vertical = Math.Abs((double)car.Position.Y - ((double)gate.Position.Y + bounds.OffsetY));
        var inMouth = lateral <= bounds.Width * 0.5 + 200
            ? vertical <= bounds.Height * 0.5 + 1000
            : lateral <= bounds.Width * 0.5 + 700 && vertical <= bounds.Height * 0.5 + 300;

        if (!_gateArmed && car.CarPhysics.Mtouch && distance < 4000 && inMouth)
        {
            _gateArmed = true;
            _armedMin = distance;
        }

        if (_gateArmed)
        {
            _armedMin = Math.Min(_armedMin, distance);
            var escape = (_goalX - car.Position.X) * (car.Position.X - _lastX)
                         + (_goalZ - car.Position.Z) * (car.Position.Z - _lastZ);

            // After actually entering the mouth, a car that breaks off beyond the min gap needs a fresh run.
            if (escape < 0
                && _armedMin > 500
                && (_armedMin < 1250 || Math.Abs((double)car.CarPhysics.Speed) > 225)
                && distance > _armedMin + 800)
            {
                _overshotUntil = _tick + 900;
                _hasRoute = false;
            }
        }

        // With bends still to come, passing beside the gate is part of the route.
        if (!_besideGate
            || !KnockedAbout
            || distance < 3000
            || Overshot
            || _hasRoute && _progressSeg < _route.Count - 2)
            return;
        var speed = Math.Abs((double)car.CarPhysics.Speed);
        var course = (CourseDeg(car) + 90) * Math.PI / 180;
        var away = (Math.Cos(course) * dx + Math.Sin(course) * dz) / distance;
        var profile = NavigationProbe.ProfileFor(car);
        var stop = speed * speed * profile.DispPerStat / (2 * Math.Max(profile.BrakeDecelStatPerTick, 0.001));

        if (away > 0.5 && distance + stop * away > OvershotLimit)
        {
            _overshotUntil = _tick + 600;
            _hasRoute = false;
        }
    }

    private const double OvershotLimit = 6500;

    // A tall ramp right before a gate on the ground throws the car over it; the road goes round.
    private bool LaunchesOverGate(LaunchCandidate ramp)
    {
        var x = (double)(_goalX - ramp.Lip.X);
        var z = (double)(_goalZ - ramp.Lip.Z);

        return World.Ground - _goalY < 100
               && World.Ground - ramp.Lip.Y > 400
               && x * (double)ramp.DX + z * (double)ramp.DZ is > 1000 and < 4500
               && Math.Abs(x * (double)ramp.DZ - z * (double)ramp.DX) < 1000;
    }

    private void AimBesideRamp(BackendCar car, ref fix64 tx, ref fix64 tz)
    {
        if (_goalKind != GoalKind.Gate
            || Nav.LaunchCandidates is not { } ramps
            || Nav.LaunchRevision != Nav.Revision
            || fix64.Abs(ApproxPosSpaceY(car) - World.Ground) > 100
            || DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) > 12000)
            return;

        foreach (var ramp in ramps)
        {
            double dx = (double)ramp.DX, dz = (double)ramp.DZ;
            var rx = (double)(ramp.Lip.X - car.Position.X);
            var rz = (double)(ramp.Lip.Z - car.Position.Z);

            if (rx * dx + rz * dz is < 800 or > 7000 || !LaunchesOverGate(ramp))
                continue;
            // Off the ramp's centre line, positive to its left.
            var gateSide = (double)(_goalX - ramp.Lip.X) * -dz + (double)(_goalZ - ramp.Lip.Z) * dx;
            var side = Math.Abs(gateSide) > 150 ? Math.Sign(gateSide) : rx * dz - rz * dx > 0 ? 1 : -1;

            if ((-rx * -dz + -rz * dx) * side > 550)
                continue;
            var ax = ramp.Lip.X + (fix64)(-dz * side * 650 - dx * 400);
            var az = ramp.Lip.Z + (fix64)(dx * side * 650 - dz * 400);

            if (!SegmentClear(
                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                (ax, ApproxPosSpaceY(car), az),
                car,
                probeUncached: true
            ))
                continue;
            tx = ax;
            tz = az;

            return;
        }
    }

    // Level with the gate and beside it, its post is in the way: drive out in front of the opening first.
    private void AimRoundPost(BackendCar car, ref fix64 tx, ref fix64 tz)
    {
        if (fix64.Abs(_goalY - World.Ground) > 100
            || fix64.Abs(ApproxPosSpaceY(car) - World.Ground) > 100
            || DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) > 2500)
            return;
        var yaw = (double)_stage.Checkpoints[_goalIndex].Rotation.Xz.Degrees * Math.PI / 180;
        double nx = -Math.Sin(yaw), nz = Math.Cos(yaw);
        var x = (double)(car.Position.X - _goalX);
        var z = (double)(car.Position.Z - _goalZ);
        var along = x * nx + z * nz;
        var across = x * nz - z * nx;

        if (Math.Abs(across) < 600 || Math.Abs(along) > Math.Abs(across) * 0.8)
            return;

        // Only once it has been pushing against something there for a while.
        if (KnockedAbout && Math.Abs((double)car.CarPhysics.Speed) < 70 && ++_wedgedTicks > 90)
        {
            _wedgedTicks = 0;
            _roundPostUntil = _tick + 240;
        }

        if (_tick >= _roundPostUntil)
            return;

        for (var i = 0; i < 2; i++)
        {
            var side = along >= 0 == (i == 0) ? 1 : -1;
            // First clear of the post, then across to the middle.
            var beyond = along * side > 700;
            var outX = _goalX + (fix64)(nx * side * 1400 + nz * across * (beyond ? 0.2 : 1.05));
            var outZ = _goalZ + (fix64)(nz * side * 1400 - nx * across * (beyond ? 0.2 : 1.05));
            var midX = _goalX + (fix64)(nx * side * 1400);
            var midZ = _goalZ + (fix64)(nz * side * 1400);

            if (BarrierBetween(outX, outZ, midX, midZ, World.Ground, probe: true)
                || BarrierBetween(car.Position.X, car.Position.Z, outX, outZ, World.Ground, probe: true))
                continue;
            tx = outX;
            tz = outZ;

            return;
        }
    }

    // Brake and handbrake together stop a car in a third of the distance.
    private bool RunningPastGate(BackendCar car)
        => Overshot
           && _goalKind == GoalKind.Gate
           && !_jumpActive
           && car.CarPhysics.Speed > (fix64)100
           && Math.Abs(AngleDiff(CourseDeg(car), AimDegTo(car, _goalX, _goalZ))) > 100;

    // The slower the car, the tighter it comes round.
    private double OvershotSpeed(BackendCar car, NavProfile profile)
    {
        var off = Math.Abs(AngleDiff(CourseDeg(car), AimDegTo(car, _goalX, _goalZ)));
        var distance = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ);

        if (off < 40 || distance > 9000)
            return double.MaxValue;
        var radius = Math.Max(distance, 1200) / (2 * Math.Sin(Math.Min(off, 90) * Math.PI / 180));

        var tighten = _gateArmed
                      && _armedMin > 600
                      && distance > 3500
                      && (double)car.CarPhysics.Speed > 0
                      && (double)car.CarPhysics.Speed < 150;

        return Math.Max(
            Math.Sqrt(Math.Max(profile.LatAccelDisp, 0.05) * ArcGrip * Math.Min(radius, tighten ? 600 : 2500))
            / Math.Max(
                profile.DispPerStat,
                0.001
            ),
            MaxSpeed(car) * 0.25
        );
    }

    private bool TryDriveClearApproach(BackendCar car, out NavigationDecision decision)
    {
        decision = default;
        var distance = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ);
        var profile = NavigationProbe.ProfileFor(car);
        var top = MaxSpeed(car);
        var speed = Math.Max(0, (double)car.CarPhysics.Speed);
        var stop = speed * speed * profile.DispPerStat / (2 * profile.BrakeDecelStatPerTick);
        var look = Math.Max(stop, (double)car.MaxRadius * 4);
        var off = Math.Abs(AngleDiff(HeadingDeg(car), AimDegTo(car, _goalX, _goalZ)));

        if (distance <= look)
            return false;

        var heading = HeadingDeg(car) * Math.PI / 180;
        var turning = off > 25;
        if (Overshot)
            top = Math.Min(top, OvershotSpeed(car, profile));
        var x = car.Position.X + (fix64)(look * (turning ? -Math.Sin(heading) : (double)(_goalX - car.Position.X) / distance));
        var z = car.Position.Z + (fix64)(look * (turning ? Math.Cos(heading) : (double)(_goalZ - car.Position.Z) / distance));
        var y = ApproxPosSpaceY(car);

        if (!SegmentClear(
            (car.Position.X, y, car.Position.Z),
            (x, y, z),
            car,
            probeUncached: true,
            clearance: (double)car.MaxRadius
        ))
            return false;

        var target = turning ? Math.Min(
            top,
            Math.Sqrt(profile.LatAccelDisp * profile.TurnRadiusQuarter)
            / profile
                .DispPerStat
        ) : top;
        var ctl = NavigationProbe.TrackSample(car, _goalX, _goalZ, target, false, profile);
        _targetSpeedNow = target;
        decision = new NavigationDecision(
            ctl.Up,
            ctl.Down,
            ctl.Left,
            ctl.Right,
            false,
            NavigationStatus.Building,
            false,
            false,
            _gateMissed
        );

        return true;
    }

    private static double RoutePosition(List<(fix64 X, fix64 Y, fix64 Z)> route, fix64 x, fix64 z)
    {
        for (var i = 1; i < route.Count; i++)
        {
            var a = route[i - 1];
            var sx = (double)(route[i].X - a.X);
            var sz = (double)(route[i].Z - a.Z);
            var len2 = sx * sx + sz * sz;
            var t = len2 <= 0 ? 0 : Math.Clamp(((double)(x - a.X) * sx + (double)(z - a.Z) * sz) / len2, 0, 1);
            var px = (double)a.X + sx * t - (double)x;
            var pz = (double)a.Z + sz * t - (double)z;

            if (px * px + pz * pz < 800 * 800)
                return i - 1 + t;
        }

        return -1;
    }

    private bool RouteFollowsLaunch(AirLinkResult approach, LaunchCandidate lane)
    {
        if (_goalKind != GoalKind.Gate || Nav.GateRoutes is not { } routes || (uint)_goalIndex >= routes.Length)
            return false;
        var route = routes[_goalIndex];
        var lead = RoutePosition(route, (fix64)approach.LeadX, (fix64)approach.LeadZ);

        return lead >= 0 && RoutePosition(route, lane.Lip.X, lane.Lip.Z) > lead;
    }

    private bool TryLaunchApproach(BackendCar car, NavigationIntent intent, out NavigationDecision decision)
    {
        decision = default;
        _leadCapActive = false;

        // A gate at the top of a road is driven up to; from the ground beside it, no jump reaches it.
        if (_jumpCooldown > 0
            || _goalKind == GoalKind.Gate
            && _climbGate == _goalIndex
            && _climbRevision == Nav.Revision
            && _climbLength > 0)
            return false;
        LaunchCandidate bestLand = default;
        (fix64 X, fix64 Y, fix64 Z) bestLip = default;
        AirLinkResult? bestRes = null;
        var frozen = _joinPlanActive
                     && _joinPlanRes is not null
                     && _goalKind == GoalKind.Gate
                     && _goalIndex == _joinPlanGate
                     && car.TotalCheckpoint == _joinPlanCkpt;
        if (!frozen)
            _joinPlanActive = false;

        if (frozen)
        {
            bestRes = _joinPlanRes;
            bestLip = _joinPlanLip;
            bestLand = _joinPlanLand;
        }

        var profJ = NavigationProbe.ProfileFor(car);
        var joinCatch = Math.Max(500.0, car.MaxRadius * 2.2);
        var turnBoundSpeed = 0.5 * profJ.TopSpeedStat * (joinCatch * 0.75) / Math.Max(profJ.TurnRadiusQuarter, 1.0);
        var joinSpeed = Math.Clamp(turnBoundSpeed, 48.0, Math.Max(55.0, MaxSpeed(car) * 0.45));
        var joinApproachSpeed = Math.Max(joinSpeed, Math.Min(MaxSpeed(car) * 0.55, 120.0));

        if (bestRes is null)
        {
            var livePower = (double)car.CarPhysics.Power;
            var bestGateD = double.MaxValue;
            var onRoute = false;
            var candList = Nav.ComputeLaunchCandidates();

            foreach (var candLand in candList)
            {
                var candLip = candLand.Lip;

                if (!ServesTarget(candLand))
                    continue;
                var gateD = DistXZ(candLand.Point.X, candLand.Point.Z, _goalX, _goalZ);

                if (onRoute && gateD >= bestGateD)
                    continue;
                var dl = Math.Sqrt((double)candLand.DX * (double)candLand.DX + (double)candLand.DZ * (double)candLand.DZ);

                if (dl < 1e-6)
                    continue;
                var dirX = (double)candLand.DX / dl;
                var dirZ = (double)candLand.DZ / dl;

                if (((double)(_goalX - candLip.X) * dirX + (double)(_goalZ - candLip.Z) * dirZ) < 0)
                    continue;
                if (!NavigationProbe.TryGetCachedJump(_stage, car, candLip, candLand, livePower, out var cj, out _)
                    || !cj.Success
                    || !cj.HasApproach
                    || cj.Path.Count < 2)
                    continue;
                // A slightly closer landing isn't worth driving past the gate and doubling back.
                var aligned = RouteFollowsLaunch(cj, candLand)
                              && (double)(candLip.X - car.Position.X) * dirX + (double)(candLip.Z - car.Position.Z) * dirZ > 0;

                if (aligned == onRoute ? gateD >= bestGateD : !aligned)
                    continue;
                onRoute = aligned;
                bestGateD = gateD;
                bestLip = candLip;
                bestLand = candLand;
                bestRes = cj;
            }

            if (bestRes is null)
            {
                LaunchCandidate targetLand = default;
                (fix64 X, fix64 Y, fix64 Z) targetLip = default;
                var targetScore = double.MaxValue;
                var targetCached = false;
                var targetProbePower = 0.0;
                var failedScore = double.MaxValue;
                var failedLipX = default(fix64);
                var failedLipZ = default(fix64);

                foreach (var candLand in candList)
                {
                    var candLip = candLand.Lip;

                    if (!ServesTarget(candLand))
                        continue;
                    var dl = Math.Sqrt((double)candLand.DX * (double)candLand.DX + (double)candLand.DZ * (double)candLand.DZ);

                    if (dl < 1e-6)
                        continue;
                    var dirX = (double)candLand.DX / dl;
                    var dirZ = (double)candLand.DZ / dl;
                    var gateAlong = (double)(_goalX - candLip.X) * dirX + (double)(_goalZ - candLip.Z) * dirZ;

                    if (gateAlong < 0 || gateAlong > 12000)
                        continue;
                    var gateD = DistXZ(candLand.Point.X, candLand.Point.Z, _goalX, _goalZ);
                    var carD = DistXZ(car.Position.X, car.Position.Z, candLip.X, candLip.Z);
                    var score = gateD + carD * 0.05;

                    if (score >= targetScore)
                        continue;

                    if (NavigationProbe.TryGetCachedJump(_stage, car, candLip, candLand, livePower, out var cachedCheck, out _))
                    {
                        if (cachedCheck.Success && cachedCheck.HasApproach)
                        {
                            targetScore = score;
                            targetLand = candLand;
                            targetLip = candLip;
                            targetCached = true;
                            targetProbePower = livePower;

                            continue;
                        }

                        continue;
                    }

                    var probeAt = Math.Clamp(livePower, 40.0, 90.0);
                    var candidateProbe = PickProbePower(car, candLip, candLand, probeAt, out var candidateFailed, 0);

                    if (candidateFailed)
                    {
                        if (score < failedScore)
                        {
                            failedScore = score;
                            failedLipX = candLip.X;
                            failedLipZ = candLip.Z;
                        }

                        continue;
                    }

                    if (NavigationProbe.TryGetCachedJump(
                        _stage,
                        car,
                        candLip,
                        candLand,
                        candidateProbe,
                        out var probeCached,
                        out _
                    )
                        && probeCached.Success
                        && probeCached.HasApproach)
                    {
                        targetScore = score;
                        targetLand = candLand;
                        targetLip = candLip;
                        targetCached = true;
                        targetProbePower = candidateProbe;

                        continue;
                    }

                    targetScore = score;
                    targetLand = candLand;
                    targetLip = candLip;
                    targetCached = false;
                    targetProbePower = candidateProbe;
                }

                if (targetScore == double.MaxValue)
                {
                    var hasFailedLip = failedScore < double.MaxValue;

                    if (!intent.Wasting && !_rechargeActive && (double)car.CarPhysics.Power < 90)
                    {
                        if (!ActivateRecharge(
                            car,
                            requireBehind: true,
                            maxDist: 60000,
                            hasExclude: hasFailedLip,
                            excludeLipX: failedLipX,
                            excludeLipZ: failedLipZ
                        )
                            && !ActivateRecharge(
                                car,
                                requireBehind: false,
                                maxDist: 60000,
                                hasExclude: hasFailedLip,
                                excludeLipX: failedLipX,
                                excludeLipZ: failedLipZ
                            ))
                            ActivateRecharge(car, requireBehind: false, maxDist: 60000);
                    }

                    if (!_rechargeActive)
                        SetLaunchHold(car, hasFailedLip ? failedLipX : _goalX, hasFailedLip ? failedLipZ : _goalZ);

                    return false;
                }

                if (targetCached)
                {
                    NavigationProbe.TryGetCachedJump(
                        _stage,
                        car,
                        targetLip,
                        targetLand,
                        targetProbePower,
                        out var cachedHit,
                        out _
                    );
                    bestRes = cachedHit;
                    bestLip = targetLip;
                    bestLand = targetLand;
                }
                else
                {
                    if (_vSession is null || _vSession.Done || !_vSession.Matches(targetLip, targetLand))
                        _vSession = new NavigationProbe.VJumpSession(_stage, car, targetLip, targetLand, targetProbePower);
                    var dlH = Math.Sqrt(
                        (double)targetLand.DX * (double)targetLand.DX + (double)targetLand.DZ * (double)targetLand.DZ
                    );

                    if (dlH > 1e-6)
                    {
                        var dxH = (double)targetLand.DX / dlH;
                        var dzH = (double)targetLand.DZ / dlH;
                        var carAlong = ((double)(car.Position.X - targetLip.X)) * dxH
                                       + ((double)(car.Position.Z - targetLip.Z))
                                       * dzH;
                        var lateral = Math.Abs(
                            (double)(car.Position.X - targetLip.X) * dzH
                            - (double)(car.Position.Z - targetLip.Z) * dxH
                        );

                        if (carAlong < 0
                            && lateral <= car.MaxRadius
                            && Math.Abs(AngleDiff(HeadingDeg(car), Math.Atan2(dzH, dxH) * 180 / Math.PI - 90)) < 12
                            && (carAlong >= -3500
                                || Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var support)
                                && support.OwnerIndex == targetLand.OwnerIndex))
                        {
                            decision = LaneDrive(
                                car,
                                targetLip.X,
                                targetLip.Z,
                                dxH,
                                dzH,
                                MaxSpeed(car),
                                NavigationStatus.ApproachingJump,
                                _gateMissed,
                                false
                            );

                            return true;
                        }

                        SetLaunchHold(car, targetLip.X - (fix64)(dxH * 3500), targetLip.Z - (fix64)(dzH * 3500));
                    }

                    return false;
                }
            }
        }

        if (bestRes is null)
            return false;
        if (!frozen)
            _joinViaGateRoute = RouteFollowsLaunch(bestRes, bestLand);
        _joinPlanActive = true;
        _joinPlanRes = bestRes;
        _joinPlanLip = bestLip;
        _joinPlanLand = bestLand;
        _joinPlanGate = _goalIndex;
        _joinPlanCkpt = car.TotalCheckpoint;
        var topNow = MaxSpeed(car);
        var swTop = Math.Abs((double)car.Stats.Swits[2]);
        if (swTop <= 0)
            swTop = 2500;
        var topAt80 = swTop * (0.5 + 80.0 / 196.0);
        var nearLaunchRamp = DistXZ(car.Position.X, car.Position.Z, bestLip.X, bestLip.Z) < 12000;


        if ((double)car.CarPhysics.Power < 74.5
            && topAt80 > bestRes.Lo * 1.02
            && Math.Max(topNow, (double)car.CarPhysics.Speed) < bestRes.Lo)
        {
            if (NavigationProbe.TryGetCachedJump(
                _stage,
                car,
                bestLip,
                bestLand,
                (double)car.CarPhysics.Power,
                out var lowerRes,
                out _
            )
                && lowerRes.Success
                && lowerRes.Lo <= Math.Max(topNow, (double)car.CarPhysics.Speed))
            {
                bestRes = lowerRes;
            }
            else
            {
                var veryLowPower = (double)car.CarPhysics.Power < 55.0 && nearLaunchRamp;
                var charged = veryLowPower
                    ? ActivateRecharge(
                        car,
                        requireBehind: false,
                        maxDist: 60000,
                        hasExclude: true,
                        excludeLipX: bestLip.X,
                        excludeLipZ: bestLip.Z
                    )
                    : StageRechargeFor(car, bestLip, bestLand)
                      || ActivateRecharge(car, requireBehind: false, maxDist: 30000);

                if (!charged)
                    charged = StageRechargeFor(car, bestLip, bestLand);

                if (charged)
                {
                    _joinPlanActive = false;
                    _status = NavigationStatus.Building;
                    _statusTarget = "recharge for launch";
                    decision = BrakeDecision(car, intent);
                    _goalKind = GoalKind.Point;
                    _goalIndex = -2;
                    _goalX = _wasteApproachX;
                    _goalZ = _wasteApproachZ;
                    _goalY = ApproxPosSpaceY(car);
                    _stagingActive = true;
                    _unreachable = false;

                    return true;
                }
            }
        }

        var leadX = (fix64)bestRes.LeadX;
        var leadZ = (fix64)bestRes.LeadZ;
        _statusTarget = "launch approach";
        var tanDeg = Math.Atan2(bestRes.LeadTanZ, bestRes.LeadTanX) * 180 / Math.PI - 90;
        var hdgErr = Math.Abs(AngleDiff(HeadingDeg(car), tanDeg));
        var tanReady = Math.Sqrt(bestRes.LeadTanX * bestRes.LeadTanX + bestRes.LeadTanZ * bestRes.LeadTanZ);
        var dirReadyX = tanReady > 1e-6 ? bestRes.LeadTanX / tanReady : 0;
        var dirReadyZ = tanReady > 1e-6 ? bestRes.LeadTanZ / tanReady : 1;
        var rdxReady = (double)(car.Position.X - leadX);
        var rdzReady = (double)(car.Position.Z - leadZ);
        var alongReady = rdxReady * dirReadyX + rdzReady * dirReadyZ;
        var latReady = Math.Abs(rdxReady * -dirReadyZ + rdzReady * dirReadyX);
        var latCatch = Math.Max(100.0, car.MaxRadius * 0.45);
        var alongCatch = Math.Max(250.0, car.MaxRadius * 1.0);
        var leadToLip = DistXZ(leadX, leadZ, bestLip.X, bestLip.Z);
        var joinReady = latReady < latCatch
                        && alongReady > -alongCatch
                        && alongReady < leadToLip + 600
                        && hdgErr < 12;
        var approachKey = $"{(int)(leadX / 50)},{(int)(leadZ / 50)},{(int)(bestLip.X / 50)},{(int)(bestLip.Z / 50)}";

        if (_joinKey != approachKey)
        {
            _joinKey = approachKey;
            _joinLineActive = false;
            _joinStageValid = false;
        }

        if (!joinReady)
        {
            // The navigation grid extends outside the walls. Leave room to turn into the lane.
            var preDist = Math.Max(900.0, car.MaxRadius * 2.0);
            var inset = car.MaxRadius + profJ.TurnRadiusQuarter;

            static double Inside(double value, double min, double max, double inset)
            {
                var margin = Math.Min(inset, (max - min) * 0.5);

                return Math.Clamp(value, min + margin, max - margin);
            }

            var preXd = Inside(
                (double)leadX - dirReadyX * preDist,
                (double)(Nav.HasWallBounds ? Nav.WallMinX : Nav.MinX),
                (double)(Nav.HasWallBounds ? Nav.WallMaxX : Nav.MaxX),
                inset
            );
            var preZd = Inside(
                (double)leadZ - dirReadyZ * preDist,
                (double)(Nav.HasWallBounds ? Nav.WallMinZ : Nav.MinZ),
                (double)(Nav.HasWallBounds ? Nav.WallMaxZ : Nav.MaxZ),
                inset
            );
            var preX = (fix64)preXd;
            var preZ = (fix64)preZd;
            var dPre = DistXZ(car.Position.X, car.Position.Z, preX, preZ);

            var remaining = leadToLip - alongReady;
            var enteringLane = alongReady >= 0
                               && remaining > 0
                               && latReady < Math.Min(remaining, joinCatch)
                               && hdgErr < 90;

            // Follow the road across intervening gaps until the validated run-up starts.
            if (_joinViaGateRoute && alongReady < -preDist)
                return false;

            if (!enteringLane && (dPre > 3000 || alongReady > 6000))
            {
                _goalKind = GoalKind.Point;
                _goalIndex = -5;
                _goalX = preX;
                _goalZ = preZ;
                _goalY = ApproxPosSpaceY(car);
                _stagingActive = true;
                _leadCapActive = true;
                _leadCapX = preX;
                _leadCapZ = preZ;
                _leadCapSpeed = joinApproachSpeed;

                if (!_joinStageValid || fix64.Abs(_joinStageX - preX) > 4000 || fix64.Abs(_joinStageZ - preZ) > 4000)
                {
                    _joinStageValid = true;
                    _joinStageX = preX;
                    _joinStageZ = preZ;
                    _hasRoute = false;
                    _sFinished = true;
                    _unreachable = false;
                }

                return false;
            }

            decision = LaneDrive(
                car,
                leadX,
                leadZ,
                dirReadyX,
                dirReadyZ,
                enteringLane ? topNow : joinApproachSpeed,
                NavigationStatus.ApproachingJump,
                _gateMissed,
                HasPowerRoute(car, intent)
            );

            return true;
        }

        if (joinReady)
        {
            _joinPlanActive = false;
            _launchPathActive = true;
            _launchRevision = Nav.Revision;
            _launchPathIdx = 0;
            _launchPath = [];
            _launchWant = [];

            for (var i = 0; i < bestRes.Path.Count; i++)
            {
                var p = bestRes.Path[i];
                _launchPath.Add(((fix64)p.X, (fix64)p.Y, (fix64)p.Z));
                _launchWant.Add(i < bestRes.PathSpeed.Count ? bestRes.PathSpeed[i] : MaxSpeed(car));
            }

            var jdx = (double)bestLand.DX;
            var jdz = (double)bestLand.DZ;
            var jl = Math.Sqrt(jdx * jdx + jdz * jdz);

            if (jl > 1e-6)
            {
                _launchDirX = jdx / jl;
                _launchDirZ = jdz / jl;
            }

            _jumpActive = true;
            _jumpAirborne = false;
            _planToLip = true;
            _jumpValidated = true;
            _jumpLip = bestLip;
            _jumpLanding = bestLand.Point;
            _jumpLandingOwner = bestLand.LandingOwnerIndex;
            _jumpCandidate = bestLand;
            _jumpSpeedMax = bestRes.Hi;
            _jumpSpeedMin = bestRes.Lo;
            _jumpStunt = bestRes.Stunt;
            _jumpBoost = bestRes.Boost
                         && !IsFarRollGate(
                             bestLand.LandingOwnerIndex,
                             bestLand.Point.X,
                             bestLand.Point.Z,
                             car
                         );
            _jumpSustainBoost = bestRes.SustainBoost;
            _jumpAltitudeHold = bestRes.Altitude != 0;
            _jumpAltitude = bestRes.Altitude;
            _groundedTicks = 0;
            _jumpTouched = false;
            _arcScratch.Clear();
            foreach (var p in bestRes.Arc)
                _arcScratch.Add(p);
            _hasRoute = false;
            _unreachable = false;
            _stagingActive = false;
            _entryActive = true;
            _approachLeadActive = false;
            decision = FollowLaunchPath(car, intent);

            return true;
        }

        _goalKind = GoalKind.Point;
        _goalIndex = -5;
        _goalX = leadX;
        _goalZ = leadZ;
        _goalY = ApproxPosSpaceY(car);
        _stagingActive = true;

        if (!_approachLeadActive || fix64.Abs(_approachLeadX - leadX) > 4000 || fix64.Abs(_approachLeadZ - leadZ) > 4000)
        {
            _approachLeadActive = true;
            _approachLeadX = leadX;
            _approachLeadZ = leadZ;
            _hasRoute = false;
            _unreachable = false;
        }

        return false;
    }

    private bool IsFarRollGate(int landingOwner, fix64 landingX, fix64 landingZ, BackendCar car)
        => (double)car.Stats.Grip > 22
           && _goalKind == GoalKind.Gate
           && fix64.Abs(_goalY - World.Ground) > 1200
           && Nav.TryGetSupportNear(_goalX, _goalZ, _goalY, out var gateSupport)
           && gateSupport.OwnerIndex == landingOwner
           && DistXZ(landingX, landingZ, _goalX, _goalZ) > 2000;

    private NavigationDecision FollowLaunchPath(BackendCar car, NavigationIntent intent)
    {
        var mad = car.CarPhysics;

        if (_jumpValidated && !_jumpAirborne && MaxSpeed(car) < _jumpSpeedMin)
        {
            if (NavigationProbe.TryGetCachedJump(
                _stage,
                car,
                _jumpLip,
                _jumpCandidate,
                (double)mad.Power,
                out var fit,
                out _
            )
                && fit.Success)
            {
                _jumpSpeedMax = fit.Hi;
                _jumpSpeedMin = fit.Lo;
                _jumpStunt = fit.Stunt;
                _jumpBoost = fit.Boost
                             && !IsFarRollGate(
                                 _jumpCandidate.LandingOwnerIndex,
                                 _jumpLanding.X,
                                 _jumpLanding.Z,
                                 car
                             );
                _jumpSustainBoost = fit.SustainBoost;
                _jumpAltitudeHold = fit.Altitude != 0;
                _jumpAltitude = fit.Altitude;
            }
            else
            {
                _launchPathActive = _entryActive = _jumpActive = _planToLip = _jumpBoost = false;
                _jumpValidated = false;
                _jumpCooldown = 0;
                _hasRoute = false;
                _unreachable = false;

                return BrakeDecision(car, intent);
            }
        }

        var sp = Math.Abs((double)mad.Speed);
        var profL = NavigationProbe.ProfileFor(car);
        var elevated = _goalKind == GoalKind.Gate && _goalY < World.Ground - 1200;
        var look = elevated
            ? Math.Clamp(sp * profL.DispPerStat * 50.0, 2000.0, 5000.0)
            : Math.Clamp(sp * profL.DispPerStat * 25.0, car.MaxRadius * 2.0, car.MaxRadius * 8.0);

        while (_launchPathIdx < _launchPath.Count - 1)
        {
            var d0 = DistXZ(car.Position.X, car.Position.Z, _launchPath[_launchPathIdx].X, _launchPath[_launchPathIdx].Z);
            var d1 = DistXZ(car.Position.X, car.Position.Z, _launchPath[_launchPathIdx + 1].X, _launchPath[_launchPathIdx + 1].Z);

            if (d1 < d0 || d0 < 120)
                _launchPathIdx++;
            else
                break;
        }

        var tgtIdx = _launchPathIdx;
        var dCur = DistXZ(car.Position.X, car.Position.Z, _launchPath[_launchPathIdx].X, _launchPath[_launchPathIdx].Z);
        var rem = Math.Max(0, look - dCur);
        var acc = 0.0;

        while (tgtIdx < _launchPath.Count - 1 && acc < rem)
        {
            acc += DistXZ(_launchPath[tgtIdx].X, _launchPath[tgtIdx].Z, _launchPath[tgtIdx + 1].X, _launchPath[tgtIdx + 1].Z);
            tgtIdx++;
        }

        var alongNow = (double)(car.Position.X - _jumpLip.X) * _launchDirX + (double)(car.Position.Z - _jumpLip.Z) * _launchDirZ;
        var tgt = _launchPath[Math.Min(tgtIdx, _launchPath.Count - 1)];
        var want = _launchWant[Math.Min(_launchPathIdx + 1, _launchWant.Count - 1)];
        var groundedNow = mad.Mtouch || mad.Wtouch || mad.OnGroundPlane;
        var flying = !groundedNow && _tick > 2;

        if (flying || alongNow > -150)
        {
            tgt = (_jumpLip.X + (fix64)(_launchDirX * (alongNow + 5000)), _jumpLip.Y, _jumpLip.Z
                   + (fix64)(_launchDirZ
                             * (alongNow
                                + 5000)));
            want = MaxSpeed(car);
        }

        if (!flying && _jumpValidated && _jumpBoost && alongNow < 0)
            want = Math.Min(want, JumpEntrySpeed);

        var ctl = NavigationProbe.TrackSample(car, tgt.X, tgt.Z, want, flying, profL);

        if (!flying && alongNow < 0)
        {
            var correction = AngleDiff(HeadingDeg(car), AimDegTo(car, tgt.X, tgt.Z));
            var desiredWheel = Math.Clamp(correction, -(double)car.Stats.TurnRadius, (double)car.Stats.TurnRadius);
            var wheel = (double)car.TurningWheelAngle.Xz.Degrees;
            var onRamp = OnLaunchRamp(car);
            ctl.Left = !onRamp && desiredWheel - wheel > 0.25;
            ctl.Right = !onRamp && desiredWheel - wheel < -0.25;
        }

        _targetSpeedNow = want;
        _status = NavigationStatus.ApproachingJump;

        return new NavigationDecision(
            ctl.Up,
            ctl.Down,
            ctl.Left,
            ctl.Right,
            ctl.Handb,
            NavigationStatus.ApproachingJump,
            _jumpActive && _jumpStunt,
            false,
            _gateMissed,
            HasPowerRoute(car, intent)
        );
    }

    private NavigationDecision BrakeDecision(BackendCar car, NavigationIntent intent)
    {
        var down = (double)car.CarPhysics.Speed > 50;

        return new NavigationDecision(
            false,
            down,
            false,
            false,
            false,
            _status,
            false,
            false,
            _gateMissed,
            HasPowerRoute(car, intent)
        );
    }

    private double _leadScale = 1;

    private bool ChooseGoal(IReadOnlyList<ClientSidePlayer> players, NavigationIntent intent, BackendCar car)
    {
        GoalKind kind;
        int index;
        fix64 gx = car.Position.X, gz = car.Position.Z, gy = car.Position.Y;
        string target;
        var closingWalls = _stage.Walls.Closing;
        var wasting = intent.Wasting || closingWalls;
        var attackSlot = intent.AttackSlot;
        _leadScale = intent.LeadScale;

        if (closingWalls && attackSlot < 0)
        {
            var bestD2 = double.MaxValue;

            for (var i = 0; i < players.Count; i++)
            {
                var p = players[i];

                if (ReferenceEquals(p, _player) || p.Car is not { } oc || oc.Wasted || p.IsFake)
                    continue;
                var dd = DistXZ(car.Position.X, car.Position.Z, oc.Position.X, oc.Position.Z);

                if (dd < bestD2)
                {
                    bestD2 = dd;
                    attackSlot = i;
                }
            }
        }

        if (_useOverride)
            return SetGoal(GoalKind.Point, -2, _overrideX, _overrideZ, fix64.Zero, car, "override");

        if (PlanHoopDetour(car, intent, out var runUpX, out var runUpZ))
            return SetGoal(GoalKind.Point, -7, runUpX, runUpZ, World.Ground, car, "repair detour");

        if (intent.RepairPriority > 0 && _stage.FixHoops.Count > 0)
        {
            var best = -1;
            var bestD = double.MaxValue;

            for (var i = 0; i < _stage.FixHoops.Count; i++)
            {
                var hoop = _stage.FixHoops[i];

                if (!hoop.IsFixHoopActive || hoop.IsDestroyed)
                    continue;
                var hoopSupports = Nav.GetSupports(
                    StageNavigation.CellOf(hoop.Position.X),
                    StageNavigation.CellOf(hoop.Position.Z)
                );
                // Hoops in the air are taken from the racing line (FlyThroughHoop), never chased.
                var hoopNearY = hoop.Position.Y + car.GroundAt;
                var hoopOk = false;

                foreach (var hs in hoopSupports)

                    if (!hs.Blocked && fix64.Abs(hs.Y - hoopNearY) <= (fix64)HoopReach)
                    {
                        hoopOk = true;

                        break;
                    }

                if (!hoopOk)
                    continue;
                var dx = (double)(hoop.Position.X - car.Position.X);
                var dz = (double)(hoop.Position.Z - car.Position.Z);
                var d = dx * dx + dz * dz;

                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }

            if (best >= 0)
            {
                var hoop = _stage.FixHoops[best];
                // Commanded gate still outranks a passed hoop only via Classic intent; here nearest active hoop.
                kind = GoalKind.Hoop;
                index = best;
                gx = hoop.Position.X;
                gz = hoop.Position.Z;
                gy = hoop.Position.Y;
                target = $"repair {best}";

                return SetGoal(kind, index, gx, gz, gy, car, target);
            }
        }

        // Hunting first; an unreachable target keeps the intercept goal and falls back to direct
        // pursuit while the planner retries.
        if (attackSlot >= 0 && attackSlot < players.Count)
        {
            var targetPlayer = players[attackSlot];

            if (targetPlayer.Car is { } tc && !tc.Wasted && !targetPlayer.IsFake)
            {
                _wasteRampActive = false;
                _wasteRampTicks = 0;
                var pt = PredictIntercept(players, attackSlot, tc, car);
                kind = GoalKind.Intercept;
                index = attackSlot;
                gx = pt.X;
                gz = pt.Z;
                gy = pt.Y;
                target = $"intercept {attackSlot}";

                return SetGoal(kind, index, gx, gz, gy, car, target);
            }
        }

        if (intent.DestinationId != 0)
            return SetGoal(
                GoalKind.Point,
                -100 - intent.DestinationId,
                intent.DestinationX,
                intent.DestinationZ,
                World.Ground,
                car,
                "destination"
            );

        if (wasting && intent.Patrol && attackSlot < 0 && intent.SeekPower && _tick >= _powerSeekBlockedUntil)
        {
            if (!_wasteRampActive
                && TryChooseWastingLaunch(
                    car,
                    out var lip,
                    out var landing,
                    out var appX,
                    out var appZ,
                    out var wdx,
                    out var wdz,
                    out var appLen,
                    requireBehind: false
                ))
            {
                _wasteRampActive = true;
                _wasteRampTicks = 0;
                _wasteLipX = lip.X;
                _wasteLipZ = lip.Z;
                _wasteApproachX = appX;
                _wasteApproachZ = appZ;
                _wasteDirX = wdx;
                _wasteDirZ = wdz;
                _wasteApproachLen = appLen;
                _jumpLip = lip;
                _jumpLanding = landing.Point;
                _jumpLandingOwner = landing.LandingOwnerIndex;
            }

            if (_wasteRampActive)
            {
                kind = GoalKind.Point;
                index = -2;
                gx = _wasteApproachX;
                gz = _wasteApproachZ;
                gy = ApproxPosSpaceY(car);
                target = "power launch";

                return SetGoal(kind, index, gx, gz, gy, car, target);
            }
        }
        else if (_wasteRampActive && !_rechargeActive)
        {
            _wasteRampActive = false;
            _wasteRampTicks = 0;
        }

        if (_rechargeActive)
        {
            kind = GoalKind.Point;
            index = -2;
            (gx, gz) = RechargeLineUpPoint(car);
            gy = ApproxPosSpaceY(car);
            target = "recharge";

            return SetGoal(kind, index, gx, gz, gy, car, target);
        }

        if (_stage.Checkpoints.Count == 0)
        {
            kind = GoalKind.Point;
            index = -4;
            target = "no gate";
            _unreachable = true;
            _unreachableReason = "no objective";

            return SetGoal(kind, index, gx, gz, gy, car, target);
        }

        var gateIdx = (int)car.CurrentCheckpoint;
        var cntAll = _stage.Checkpoints.Count;

        if (intent.Wasting && cntAll > 0)
        {
            if (_patrolGate < 0 || _patrolGate >= cntAll)
                _patrolGate = Math.Clamp(gateIdx, 0, cntAll - 1);
            var patrolGate = _stage.Checkpoints[_patrolGate];

            if (DistXZ(car.Position.X, car.Position.Z, patrolGate.Position.X, patrolGate.Position.Z) < 3000)
            {
                for (var step = 0; step < cntAll; step++)
                {
                    _patrolGate = (_patrolGate + 1) % cntAll;

                    if (Math.Abs((double)_stage.Checkpoints[_patrolGate].Position.Y - World.Ground) <= 1200)
                        break;
                }
            }

            gateIdx = _patrolGate;
        }

        // Wasters skip the stunt-gated checkpoints; the ground planner cannot reach an elevated deck.
        if (intent.Wasting && cntAll > 0)
        {
            for (var step = 0; step < cntAll; step++)
            {
                var gi = (gateIdx + step) % cntAll;

                if (Math.Abs((double)_stage.Checkpoints[gi].Position.Y - World.Ground) <= 1200)
                {
                    gateIdx = gi;

                    break;
                }
            }
        }

        if (gateIdx >= _stage.Checkpoints.Count)
            gateIdx = 0;
        var gate = _stage.Checkpoints[gateIdx];
        kind = GoalKind.Gate;
        index = gateIdx;
        gx = gate.Position.X;
        gz = gate.Position.Z;
        gy = gate.Position.Y;
        target = $"gate {gateIdx}";

        if (car.TotalCheckpoint != _lastTotalCheckpoint)
        {
            _lastTotalCheckpoint = car.TotalCheckpoint;
            _searchGrowth = 1;
            _jumpCooldown = 0;
            _gateMissed = false;
            _gateMinDist = double.MaxValue;
        }

        if (!intent.Wasting && ReturnsToClimb(car, gateIdx, gate.Position, out var startX, out var startZ))
            return SetGoal(GoalKind.Point, -6, startX, startZ, ApproxPosSpaceY(car), car, "climb start");

        return SetGoal(kind, index, gx, gz, gy, car, target);
    }

    private bool _returning;

    // A car that fell off the road up to a high gate has to go back to where that road leaves the ground.
    private bool ReturnsToClimb(BackendCar car, int gateIndex, f64Vector3 gate, out fix64 startX, out fix64 startZ)
    {
        startX = startZ = default;

        if (_climbGate != gateIndex || _climbRevision != Nav.Revision || _climbLength <= _climbFoot)
            return _returning = false;
        var back = Math.Min(_climbFoot + 3000, _climbLength);
        startX = gate.X - (fix64)(_climbX * back);
        startZ = gate.Z - (fix64)(_climbZ * back);
        var along = (double)(gate.X - car.Position.X) * _climbX + (double)(gate.Z - car.Position.Z) * _climbZ;

        if (_returning)
            return _returning = DistXZ(car.Position.X, car.Position.Z, startX, startZ) > 2000;

        return _returning = car.CarPhysics.Grounded
                            && World.Ground - ApproxPosSpaceY(car) < 100
                            && along < _climbFoot - 1500;
    }

    private bool SetGoal(GoalKind kind, int index, fix64 gx, fix64 gz, fix64 gy, BackendCar car, string target)
    {
        var changed = kind != _chosenKind
                      || index != _chosenIndex
                      || (kind == GoalKind.Intercept
                          && (fix64.Abs(gx - _chosenX) > 1500
                              || fix64.Abs(gz - _chosenZ) > 1500
                              || (_chosenKind == GoalKind.Intercept && _sFinished && _tick - _sPlanTick > 24)))
                      || car.TotalCheckpoint != _chosenCkpt;
        // A new gate owns the road from here; a stale route to the previous gate must not drive
        // the car past the checkpoint. Other goal churn keeps its route on screen.
        var gateChanged = kind == GoalKind.Gate
                          && _chosenKind == GoalKind.Gate
                          && (index != _chosenIndex || car.TotalCheckpoint != _chosenCkpt);
        var keepRoute = changed && _hasRoute && _route.Count > 1 && !gateChanged;
        var sameIntercept = kind == GoalKind.Intercept && _chosenKind == GoalKind.Intercept;
        _chosenKind = kind;
        _chosenIndex = index;
        if (kind == GoalKind.Gate)
            _gateIndex = index;
        _chosenX = gx;
        _chosenZ = gz;
        _chosenY = gy;
        _chosenCkpt = car.TotalCheckpoint;
        _goalKind = kind;
        _goalIndex = index;
        _goalX = gx;
        _goalZ = gz;
        _goalY = gy;
        _goalTotalCheckpoint = car.TotalCheckpoint;
        _statusTarget = target;

        if (changed)
        {
            if (!keepRoute)
                _hasRoute = false;
            // A moving intercept target updates its lead constantly; do not abort an A* search
            // that is still in progress just because the lead shifted.
            if (!(sameIntercept && !_sFinished))
                _sFinished = true;
            _unreachable = false;
        }

        return changed;
    }

    private readonly record struct NodeKey(int Cx, int Cz, int Yq);

    private double CourseDeg(BackendCar car)
    {
        if (!_hasLastPos)
            return HeadingDeg(car);
        var dx = (double)(car.Position.X - _lastX);
        var dz = (double)(car.Position.Z - _lastZ);

        if (Math.Sqrt(dx * dx + dz * dz) < 1)
            return HeadingDeg(car);

        return Math.Atan2(dz, dx) * 180 / Math.PI - 90;
    }

    private List<(fix64 X, fix64 Y, fix64 Z)> BuildEntryArc(
        BackendCar car,
        (fix64 X, fix64 Y, fix64 Z) lip,
        LaunchCandidate land,
        double straightLen,
        out fix64 startX,
        out fix64 startZ,
        out double tanX,
        out double tanZ
    )
    {
        startX = lip.X;
        startZ = lip.Z;
        tanX = 0;
        tanZ = 1;
        var empty = new List<(fix64 X, fix64 Y, fix64 Z)>();

        return empty;
        var prof = NavigationProbe.ProfileFor(car);

        if (0.001 >= prof.AccelStatPerTick || 0.001 >= prof.DispPerStat || 0.001 >= prof.LatAccelDisp)
            return empty;
        var dl = Math.Sqrt((double)land.DX * (double)land.DX + (double)land.DZ * (double)land.DZ);

        if (1e-6 >= dl)
            return empty;
        var fx = (double)land.DX / dl;
        var fz = (double)land.DZ / dl;
        var nx = fz;
        var nz = -fx;
        var jk = NavigationProbe.JumpKey(_stage, car, lip, land);
        var lo = MaxSpeed(car) * 0.85;
        if (NavigationProbe.TryGetCachedJump(_stage, jk, out var cjA) && cjA.Success)
            lo = cjA.Lo;
        var k2 = 2 * prof.AccelStatPerTick * prof.DispPerStat;
        var b = Math.Pow(lo * prof.DispPerStat, 2) - k2 * straightLen;

        if (0 >= b || k2 >= prof.LatAccelDisp)
            return empty;
        var radius = Math.Max(prof.TurnRadiusQuarter, b / (prof.LatAccelDisp - k2));

        if (radius >= straightLen * 0.9)
            return empty;
        var straightAfter = straightLen - radius;
        var ve2 = lo * lo - 2 * prof.AccelStatPerTick * straightAfter / prof.DispPerStat;

        if (0 >= ve2)
            return empty;
        var ve = Math.Sqrt(ve2);

        if (ve > MaxSpeed(car))
            return empty;
        var accelDist = prof.DispPerStat * ve * ve / (2 * prof.AccelStatPerTick);
        var approxY = ApproxPosSpaceY(car);

        foreach (var side in new[] { 1.0, -1.0 })
        {
            var ex = (double)lip.X - fx * straightAfter;
            var ez = (double)lip.Z - fz * straightAfter;
            var cx = ex + nx * side * radius;
            var cz = ez + nz * side * radius;
            var sx = cx - fx * radius;
            var sz = cz - fz * radius;
            var ax = sx + nx * side * accelDist;
            var az = sz + nz * side * accelDist;
            var pts = new List<(fix64 X, fix64 Y, fix64 Z)>();
            var ok = true;
            var steps = Math.Max(4, (int)(radius * Math.PI / 2 / StageNavigation.CellSize));

            for (var i = 0; i <= steps && ok; i++)
            {
                var th = (i / (double)steps) * Math.PI / 2;
                var px = i == 0 ? ax : cx + radius * (-fx * Math.Cos(th) - nx * side * Math.Sin(th));
                var pz = i == 0 ? az : cz + radius * (-fz * Math.Cos(th) - nz * side * Math.Sin(th));
                var fx64 = (fix64)px;
                var fz64 = (fix64)pz;

                if (fx64 < Nav.MinX || fx64 > Nav.MaxX || fz64 < Nav.MinZ || fz64 > Nav.MaxZ)
                {
                    ok = false;

                    break;
                }

                if (!Nav.TryGetSupportNear(fx64, fz64, approxY, out var sup) || sup.Blocked)
                {
                    ok = false;

                    break;
                }

                pts.Add((fx64, sup.Y, fz64));
            }

            if (!ok || pts.Count == 0)
                continue;
            var route = new List<(fix64 X, fix64 Y, fix64 Z)>();
            route.Add(pts[0]);

            for (var i = 1; i < pts.Count && ok; i++)
            {
                var prevP = route[^1];
                var curP = pts[i];

                if (!Nav.StepClear(prevP.X, prevP.Z, prevP.Y, curP.X, curP.Z, curP.Y))
                {
                    ok = false;

                    break;
                }

                route.Add(curP);
            }

            if (!ok)
                continue;
            var lastP = route[^1];

            if (!Nav.StepClear(lastP.X, lastP.Z, lastP.Y, lip.X, lip.Z, lip.Y))
                continue;
            route.Add(lip);
            route.Add(land.Point);
            startX = pts[0].X;
            startZ = pts[0].Z;
            tanX = -nx * side;
            tanZ = -nz * side;

            return route;
        }

        return empty;
    }

    private bool TryCommitJump(BackendCar car)
    {
        if (_useOverride)
            return false;
        (fix64 X, fix64 Y, fix64 Z) lip = default;
        LaunchCandidate landing = default;
        var anyCandidate = false;
        var livePower = (double)car.CarPhysics.Power;
        var launches = Nav.ComputeLaunchCandidates();

        foreach (var (_, index) in FindLaunchCandidates(car))
        {
            var candLanding = launches[index];
            var candLip = candLanding.Lip;
            var dirX = (double)candLanding.DX;
            var dirZ = (double)candLanding.DZ;
            var behind = (double)(car.Position.X - candLip.X) * dirX + (double)(car.Position.Z - candLip.Z) * dirZ;

            if (behind >= 0)
                continue;
            var profC = NavigationProbe.ProfileFor(car);
            var runUpC = Math.Clamp(
                profC.DispPerStat * Math.Pow(TopSpeed(car), 2) / (2 * Math.Max(profC.AccelStatPerTick, 0.001)),
                4000,
                30000
            );

            if (behind < -(runUpC + 3000))
                continue;
            var dLipGoal = DistXZ(candLip.X, candLip.Z, _chosenX, _chosenZ);
            var dl2 = Math.Sqrt(dirX * dirX + dirZ * dirZ);

            if (dl2 > 1e-6)
            {
                var aimJ = Math.Atan2(dirZ / dl2, dirX / dl2) * 180 / Math.PI - 90;

                if (Math.Abs(AngleDiff(HeadingDeg(car), aimJ)) > 20)
                    continue;
            }

            var dLandGoal = DistXZ(candLanding.Point.X, candLanding.Point.Z, _chosenX, _chosenZ);

            var trivialHop = dLipGoal - dLandGoal < 1000
                             && DistXZ(candLip.X, candLip.Z, candLanding.Point.X, candLanding.Point.Z) < 1200
                             && Math.Abs((double)(candLanding.Point.Y - candLip.Y)) < 100;

            if (dLandGoal >= dLipGoal
                || trivialHop
                || dLipGoal >= DistXZ(car.Position.X, car.Position.Z, _chosenX, _chosenZ))
                continue;
            if (_chosenKind == GoalKind.Gate
                && (double)_chosenY < (double)World.Ground - 1200
                && (double)candLanding.Point.Y
                > (double)World.Ground - 400)
                continue;
            if (NavigationProbe.TryGetCachedJump(_stage, car, candLip, candLanding, livePower, out var known, out _)
                && !known.Success)
                continue;
            lip = candLip;
            landing = candLanding;
            anyCandidate = true;

            break;
        }

        if (!anyCandidate)
            return false;

        if (NavigationProbe.TryGetCachedJump(_stage, car, lip, landing, livePower, out var cachedJump, out _))
        {
            if (!cachedJump.Success)
                return false;
            _jumpActive = true;
            _jumpAirborne = false;
            _jumpStunt = cachedJump.Stunt;
            _jumpBoost = cachedJump.Boost;
            _jumpSustainBoost = cachedJump.SustainBoost;
            _jumpAltitudeHold = cachedJump.Altitude != 0;
            _jumpAltitude = cachedJump.Altitude;
            _jumpLip = lip;
            _jumpLanding = landing.Point;
            _jumpLandingOwner = landing.LandingOwnerIndex;
            _jumpSpeedMax = cachedJump.Hi;
            _jumpSpeedMin = cachedJump.Lo;
            _planToLip = true;
            _jumpValidated = true;
            _jumpCandidate = landing;
            _arcScratch.Clear();
            foreach (var p in cachedJump.Arc)
                _arcScratch.Add(p);

            return true;
        }

        var probePower = PickProbePower(car, lip, landing, livePower, out var allFailed, 5);

        if (allFailed)
            return false;
        var jumpKey = NavigationProbe.JumpKey(_stage, car, lip, landing, probePower);

        if (_vSession is { Done: false } pv0 && pv0.Key != jumpKey)
            return false;
        if (_vSession is null || _vSession.Key != jumpKey || _vSession.Done)
            _vSession = new NavigationProbe.VJumpSession(_stage, car, lip, landing, probePower);

        return false;
    }

    private PriorityQueue<NodeKey, double>? _sOpen;

    /// <summary>The cheapest way found to a node; the start has no previous one.</summary>
    private struct NodeState
    {
        public double Cost;
        public NodeKey Previous;
        public bool HasPrevious;
    }

    // Nearly every cell has nodes at one height only; the rest go in a list.
    private struct SearchCell
    {
        public List<NavSupport>? Supports;
        public double Heuristic;
        public int HeuristicEpoch;
        public bool Reached;
        public int Step;
        public NodeState Node;
        public List<(int Step, NodeState Node)>? OtherNodes;
    }

    private readonly CellTiles<SearchCell> _sCells = new();

    /// <summary>A null reference while the search has not reached the node.</summary>
    private ref NodeState FindNode(NodeKey key)
    {
        ref var cell = ref _sCells.Slot(key.Cx, key.Cz);

        if (cell.Reached && cell.Step == key.Yq)
            return ref cell.Node;

        if (cell.OtherNodes is not null)
            foreach (ref var other in CollectionsMarshal.AsSpan(cell.OtherNodes))
                if (other.Step == key.Yq)
                    return ref other.Node;

        return ref Unsafe.NullRef<NodeState>();
    }

    private void SetNode(NodeKey key, in NodeState state)
    {
        ref var known = ref FindNode(key);

        if (!Unsafe.IsNullRef(ref known))
        {
            known = state;

            return;
        }

        ref var cell = ref _sCells.Slot(key.Cx, key.Cz);

        if (cell.Reached)
        {
            (cell.OtherNodes ??= []).Add((key.Yq, state));

            return;
        }

        cell.Reached = true;
        cell.Step = key.Yq;
        cell.Node = state;
    }

    // Cached heuristics from an earlier epoch were for another goal. Cleared cells hold zero, so it starts at one.
    private int _sHeurEpoch = 1;

    private List<NavSupport> SearchSupports(int cx, int cz)
    {
        ref var cached = ref _sCells.Slot(cx, cz).Supports;

        return cached ??= Nav.GetSupports(cx, cz);
    }

    private List<NavSupport>? SearchCachedSupports(int cx, int cz)
    {
        ref var cached = ref _sCells.Slot(cx, cz).Supports;

        return cached ??= Nav.TryGetCachedSupports(cx, cz);
    }

    private Func<NodeKey, bool>? _sGoalTest;

    private readonly record struct SearchKey(
        GoalKind Kind,
        int Index,
        int Total,
        bool Preplan,
        bool PlanToLip,
        int LipX,
        int LipZ
    );

    private SearchKey SearchKeyOf()
        => new(
            _goalKind,
            _goalIndex,
            _goalTotalCheckpoint,
            _preplanMode,
            _planToLip,
            (int)(_jumpLip.X / 100),
            (int)(_jumpLip.Z / 100)
        );

    private string SearchKeyText(in SearchKey key)
        => $"{key.Kind}|{key.Index}|{key.Total}|{key.Preplan}|{key.PlanToLip}|{key.LipX}|{key.LipZ}";

    // Straight-line distance says little about the way round a barrier, so each failed gate search doubles the next.
    private int _searchGrowth = 1;
    private SearchKey _sKey;
    private int _sExpansions;
    private fix64 _sStartX;
    private fix64 _sStartZ;
    private bool _sFinished = true;
    private int _sPlanTick;
    private double _heurW = 0.9;
    private double _groundPenalty;
    private bool _longSearch;
    private double _sGateDirX;
    private fix64 _sGatePrevX;
    private fix64 _sGatePrevZ;
    private bool _sStaging;
    private double _sGateDirZ;
    private double _sGateOutX;
    private double _sGateOutZ;
    private bool _preplanMode;
    private bool _sIsPreplan;
    private List<(fix64 X, fix64 Y, fix64 Z)>? _prefetchRoute;
    private double _prefetchCost;
    private int _prefetchForTotal = -1;
    private long _prefetchRevision = -1;

    private void TryPreplanNextGate(BackendCar car, NavigationIntent intent)
    {
        if (!_hasRoute || _goalKind != GoalKind.Gate || _stage.Checkpoints.Count < 2)
            return;
        if (_prefetchRoute is not null && _prefetchForTotal == car.TotalCheckpoint + 1)
            return;
        if (DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) > 8000)
            return;
        if (_sOpen is { Count: > 0 } && !_sIsPreplan)
            return;
        var nextIdx = car.CurrentCheckpoint + 1;
        if (nextIdx >= _stage.Checkpoints.Count)
            nextIdx = 0;
        var gate = _stage.Checkpoints[nextIdx];
        var sKind = _goalKind;
        var sIndex = _goalIndex;
        var sX = _goalX;
        var sZ = _goalZ;
        var sY = _goalY;
        var sTotal = _goalTotalCheckpoint;
        var sRoute = _route;
        var sHas = _hasRoute;
        var sCost = _routeCost;
        var sStatus = _status;
        var sUnreach = _unreachable;
        var sReason = _unreachableReason;
        var sRev = _routeRevision;
        var sProg = _progressSeg;
        _goalKind = GoalKind.Gate;
        _goalIndex = nextIdx;
        _goalX = gate.Position.X;
        _goalZ = gate.Position.Z;
        _goalY = gate.Position.Y;
        _preplanMode = true;
        _hasRoute = false;
        var ok = TryPlan(car, intent);
        _preplanMode = false;

        if (ok)
        {
            _prefetchRoute = _route;
            _prefetchCost = _routeCost;
            _prefetchForTotal = car.TotalCheckpoint + 1;
            _prefetchRevision = Nav.Revision;
        }

        _goalKind = sKind;
        _goalIndex = sIndex;
        _goalX = sX;
        _goalZ = sZ;
        _goalY = sY;
        _goalTotalCheckpoint = sTotal;
        _route = sRoute;
        _hasRoute = sHas;
        _routeCost = sCost;
        _status = sStatus;
        _unreachable = sUnreach;
        _unreachableReason = sReason;
        _routeRevision = sRev;
        _progressSeg = sProg;
    }

    public readonly record struct LaunchCandidate(
        (fix64 X, fix64 Y, fix64 Z) Lip,
        (fix64 X, fix64 Y, fix64 Z) Point,
        fix64 DX,
        fix64 DZ,
        int OwnerIndex,
        int LandingOwnerIndex);

    private long _lipRevision = long.MinValue;
    private readonly Dictionary<long, LaunchCandidate> _lipByCell = [];

    private static double DistXZ(fix64 x1, fix64 z1, fix64 x2, fix64 z2)
    {
        var dx = (double)(x2 - x1);
        var dz = (double)(z2 - z1);

        return Math.Sqrt(dx * dx + dz * dz);
    }

    internal static double HeadingDeg(BackendCar car)
    {
        var nose = car.CarPhysics.NoseDirection;
        var nx = (double)nose.X;
        var nz = (double)nose.Z;

        if (Math.Max(nx * nx + nz * nz, 0.0025) != 0.0025)
        {
            var a = Math.Atan2(nz, nx) * 180 / Math.PI - 90;

            return a - 360 * Math.Round(a / 360);
        }

        var d = (double)car.Rotation.Xz.Degrees % 360;
        if (d > 180)
            d -= 360;
        if (d < -180)
            d += 360;

        return d;
    }

    private static double AimDegTo(BackendCar car, fix64 x, fix64 z)
    {
        var dx = (double)(x - car.Position.X);
        var dz = (double)(z - car.Position.Z);
        var d = Math.Atan2(dz, dx) * 180 / Math.PI - 90;
        while (d > 180)
            d -= 360;
        while (d < -180)
            d += 360;

        return d;
    }

    private static double AngleDiff(double from, double to)
    {
        var d = to - from;
        while (d > 180)
            d -= 360;
        while (d < -180)
            d += 360;

        return d;
    }

    private static double TopSpeed(BackendCar car)
    {
        var top = Math.Abs((double)car.Stats.Swits[2]);

        return top > 0 ? top : 2500;
    }

    private static double MaxSpeed(BackendCar car) => NavigationProbe.AvailableTopSpeed(car);

    private static fix64 ApproxPosSpaceY(BackendCar car) => car.Position.Y + car.GroundAt;

    private NavigationDecision InterceptPursuit(
        BackendCar car,
        bool gateMissed,
        bool hasPower,
        IReadOnlyList<ClientSidePlayer> players
    )
    {
        _pursuing = true;
        var speedNow = Math.Abs((double)car.CarPhysics.Speed);
        var hdgDeg = HeadingDeg(car);
        var hdgRadI = hdgDeg * Math.PI / 180;
        var fwdX = -Math.Sin(hdgRadI);
        var fwdZ = Math.Cos(hdgRadI);
        var rightX = fwdZ;
        var rightZ = -fwdX;
        var avoidShift = 0.0;
        var avoidLook = 2600.0 + speedNow * 25.0;

        // Steer around bystanders: only the chosen target is for ramming.
        for (var oi = 0; oi < players.Count; oi++)
        {
            if (oi == _goalIndex)
                continue;
            var op = players[oi];

            if (ReferenceEquals(op, _player) || op.IsFake || op.Car is not { } oc || oc.Wasted)
                continue;
            if (fix64.Abs(oc.Position.Y - car.Position.Y) > car.MaxRadius + oc.MaxRadius)
                continue;
            var odx = (double)(oc.Position.X - car.Position.X);
            var odz = (double)(oc.Position.Z - car.Position.Z);
            var aheadO = odx * fwdX + odz * fwdZ;
            var clearO = Math.Max(520.0, (car.MaxRadius + oc.MaxRadius) * 1.25);

            if (aheadO < -clearO * 0.5 || aheadO > avoidLook + clearO)
                continue;
            var latO = odx * rightX + odz * rightZ;

            if (Math.Abs(latO) >= clearO * 1.15)
                continue;
            var sideO = Math.Abs(latO) > 35 ? -Math.Sign(latO) : (_player.Index < op.Index ? -1 : 1);
            var shiftO = sideO * (clearO * 1.25 - Math.Abs(latO));
            if (Math.Abs(shiftO) > Math.Abs(avoidShift))
                avoidShift = shiftO;
        }

        var aimX = (double)_goalX;
        var aimZ = (double)_goalZ;

        if (Math.Abs(avoidShift) > 1)
        {
            var maxShift = Math.Max(650.0, car.MaxRadius * 1.8);
            var cap = Math.Clamp(avoidShift, -maxShift, maxShift);
            aimX += rightX * cap;
            aimZ += rightZ * cap;
        }

        var offP = AngleDiff(hdgDeg, AimDegTo(car, (fix64)aimX, (fix64)aimZ));
        _status = NavigationStatus.Driving;
        var absOff = Math.Abs(offP);

        // A constant-lock arc from the current heading reaches a point at bearing `off` and
        // distance d only if R <= d / (2 sin off). Steering at a target inside that circle
        // orbits it, so slow until the circle fits, or run straight out to open the distance.
        var prof = NavigationProbe.ProfileFor(car);
        var aimDist = DistXZ(car.Position.X, car.Position.Z, (fix64)aimX, (fix64)aimZ);
        var sinOff = Math.Sin(Math.Min(absOff, 90.0) * Math.PI / 180);
        var allowedR = sinOff > 0.05 ? aimDist / (2 * sinOff) : double.MaxValue;
        var lat = Math.Max(prof.LatAccelDisp, 0.05);
        var minR = Math.Max(250.0, prof.TurnRadiusQuarter * 0.35);
        double RadiusAt(double v) => Math.Max(minR, Math.Pow(v * prof.DispPerStat, 2) / lat);

        var throttle = true;
        var brake = false;
        var steer = true;

        // A slow target behind us is worth a run-up: keep going until the return leg is long
        // enough to arrive near top speed instead of turning back at half pace.
        var targetSlow = false;
        var targetSpeed = _goalIndex >= 0 && _goalIndex < players.Count && players[_goalIndex].Car is { } tsCar
            ? Math.Abs((double)tsCar.CarPhysics.Speed)
            : 0.0;

        // Pushing against a target at walking pace does no damage; pull away from it to open a run-up.
        var contactRange = (double)car.MaxRadius * 3;
        _ramPinned = _ramBackoff == 0 && aimDist < contactRange && speedNow < prof.TopSpeedStat * 0.15 ? _ramPinned + 1 : 0;

        if (_ramPinned > 30)
        {
            _ramPinned = 0;
            _ramBackoff = 90;
        }

        if (_ramBackoff > 0)
        {
            _ramBackoff = aimDist > 1500 ? 0 : _ramBackoff - 1;

            if (_ramBackoff > 0)
                return new NavigationDecision(
                    absOff > 90,
                    absOff <= 90,
                    false,
                    false,
                    false,
                    NavigationStatus.Driving,
                    false,
                    false,
                    gateMissed,
                    hasPower
                );
        }

        // A moving target drifts out of any orbit by itself; the handbrake chase keeps pace with it.
        if (targetSpeed > prof.TopSpeedStat * 0.35)
            return new NavigationDecision(
                true,
                false,
                offP > 3,
                offP < -3,
                absOff > 40 && speedNow > 20,
                NavigationStatus.Driving,
                false,
                false,
                gateMissed,
                hasPower
            );

        if (_goalIndex >= 0
            && _goalIndex < players.Count
            && players[_goalIndex].Car is { } runTarget
            && targetSpeed < prof.TopSpeedStat * 0.15)
        {
            // A target coming at us is its own run-up; only back off from one that is parked.
            var tn = runTarget.CarPhysics.NoseDirection;
            var toUsX = (double)(car.Position.X - runTarget.Position.X);
            var toUsZ = (double)(car.Position.Z - runTarget.Position.Z);
            var approaching = Math.Abs((double)runTarget.CarPhysics.Speed) > prof.TopSpeedStat * 0.05
                              && toUsX * (double)tn.X + toUsZ * (double)tn.Z > 0;
            targetSlow = !approaching;
        }

        var vTurn = prof.TopSpeedStat * 0.5;
        var vRam = prof.TopSpeedStat * 0.85;
        var runway = Math.Clamp(
            prof.DispPerStat * (vRam * vRam - vTurn * vTurn) / (2 * Math.Max(prof.AccelStatPerTick, 0.05)),
            2000,
            12000
        );

        if (targetSlow && absOff > 90 && aimDist < runway)
            steer = false;
        else if (RadiusAt(speedNow) * 1.1 > allowedR)
        {
            if (minR * 1.15 > allowedR)
            {
                // Too close to turn in at any speed: run out straight and come back with pace.
                steer = false;
            }
            else
            {
                var vFit = Math.Sqrt(allowedR / 1.1 * lat) / prof.DispPerStat;
                throttle = speedNow < vFit;
                brake = speedNow > vFit * 1.05;
            }
        }

        return new NavigationDecision(
            throttle,
            brake,
            steer && offP > 3,
            steer && offP < -3,
            false,
            NavigationStatus.Driving,
            false,
            false,
            gateMissed,
            hasPower
        );
    }

    private bool InterceptLineClear(BackendCar car)
    {
        if (_goalKind != GoalKind.Intercept)
            return false;
        _smoothBudget = 4000;
        var y = ApproxPosSpaceY(car);
        var dx = (double)(_goalX - car.Position.X);
        var dz = (double)(_goalZ - car.Position.Z);
        var len = Math.Sqrt(dx * dx + dz * dz);
        var steps = Math.Max(1, (int)(len / StageNavigation.CellSize));

        for (var s = 1; s < steps; s++)
        {
            if (--_smoothBudget < 0)
                return false;
            var t = (double)s / steps;
            var x = car.Position.X + (fix64)(dx * t);
            var z = car.Position.Z + (fix64)(dz * t);
            var supports = Nav.GetSupports(StageNavigation.CellOf(x), StageNavigation.CellOf(z));
            var bestDy = double.MaxValue;
            var nearestBlocked = true;

            foreach (var sup in supports)
            {
                var dy = Math.Abs((double)(sup.Y - y));

                if (dy > 600 || dy >= bestDy)
                    continue;
                bestDy = dy;
                nearestBlocked = sup.Blocked;
            }

            if (nearestBlocked)
                return false;
        }

        return true;
    }

    private bool TrackStuck(BackendCar car)
    {
        if (_tick % 15 != 0)
            return false;
        var heading = HeadingDeg(car);

        if (_stuckSamples > 0)
        {
            var turned = Math.Abs(AngleDiff(_lastHeadingD, heading)) > 8;
            var movedDist = DistXZ(car.Position.X, car.Position.Z, _sampleX, _sampleZ);
            var moved = movedDist > 150;
            if (turned && movedDist > 30)
                _stuckCount = 0;
            else if (!moved && (Math.Abs((double)car.CarPhysics.Speed) > 120 || movedDist < 30))
                _stuckCount += movedDist < 1 ? 2 : 1;
            else if (moved)
                _stuckCount = 0;
        }

        _stuckSamples++;
        _sampleX = car.Position.X;
        _sampleZ = car.Position.Z;
        _lastHeadingD = heading;

        if (_tick - _slowTick >= 60)
        {
            if (_slowTick > 0
                && Math.Abs((double)car.CarPhysics.Speed) > 0
                && DistXZ(
                    car.Position.X,
                    car.Position.Z,
                    _slowX,
                    _slowZ
                )
                < 400)
                _slowCount++;
            else
                _slowCount = 0;
            _slowX = car.Position.X;
            _slowZ = car.Position.Z;
            _slowTick = _tick;
        }

        if (_tick - _slow2Tick >= 600)
        {
            if (_slow2Tick > 0 && DistXZ(car.Position.X, car.Position.Z, _slow2X, _slow2Z) < 2000)
                _slow2Count++;
            else
                _slow2Count = 0;
            _slow2X = car.Position.X;
            _slow2Z = car.Position.Z;
            _slow2Tick = _tick;
        }

        var crawling = _status == NavigationStatus.Driving && fix64.Abs(car.CarPhysics.Speed) < 30;

        return _stuckCount >= 4 || _slowCount >= (crawling ? 2 : 3) || _slow2Count >= 2;
    }

    private bool ReverseSafe(BackendCar car)
    {
        var rad = HeadingDeg(car) * Math.PI / 180;
        var fx = -Math.Sin(rad);
        var fz = Math.Cos(rad);
        var nearY = ApproxPosSpaceY(car);

        for (var d = 500; d <= 2000; d += 500)
        {
            var px = car.Position.X - (fix64)(fx * d);
            var pz = car.Position.Z - (fix64)(fz * d);

            if (Nav.HasWallBounds)
            {
                var pxd = (double)px;
                var pzd = (double)pz;

                if (Math.Min(pxd, (double)Nav.WallMinX) != (double)Nav.WallMinX)
                    return false;
                if (Math.Max(pxd, (double)Nav.WallMaxX) != (double)Nav.WallMaxX)
                    return false;
                if (Math.Min(pzd, (double)Nav.WallMinZ) != (double)Nav.WallMinZ)
                    return false;
                if (Math.Max(pzd, (double)Nav.WallMaxZ) != (double)Nav.WallMaxZ)
                    return false;
            }

            if (!Nav.TryGetSupportNear(px, pz, nearY, out var s))
                return false;
            if (s.Blocked || fix64.Abs(s.Y - nearY) > 1200)
                return false;
        }

        return true;
    }

    private bool LeftCorridor(BackendCar car)
    {
        if (!_hasRoute || _route.Count < 2)
            return false;
        var best = double.MaxValue;

        for (var i = _progressSeg; i < _route.Count - 1; i++)
        {
            var a = _route[i];
            var b = _route[i + 1];
            var vx = (double)(b.X - a.X);
            var vz = (double)(b.Z - a.Z);
            var wx = (double)(car.Position.X - a.X);
            var wz = (double)(car.Position.Z - a.Z);
            var len2 = vx * vx + vz * vz;
            var t = len2 <= 0 ? 0 : Math.Clamp((wx * vx + wz * vz) / len2, 0, 1);
            var dx = wx - vx * t;
            var dz = wz - vz * t;
            var d = dx * dx + dz * dz;
            if (d < best)
                best = d;

            if (best < 1800 * 1800)
                return false;
        }

        return best > 1800.0 * 1800.0;
    }

    private bool HasPowerRoute(BackendCar car, NavigationIntent intent)
        => intent.Wasting && TryFindLaunch(car, out _, out _);

    private bool ServesTarget(LaunchCandidate ramp)
    {
        if (fix64.Abs(ramp.Point.Y - _goalY) > 2000)
            return false;
        if (_goalKind != GoalKind.Gate)
            return true;

        return ServesGate(_stage, ramp, _goalIndex);
    }

    // A successful landing on another road does not make it an approach to this gate.
    internal static bool ServesGate(BackendStage stage, LaunchCandidate ramp, int gateIndex)
    {
        var gate = stage.Checkpoints[gateIndex];

        if (fix64.Abs(ramp.Point.Y - gate.Position.Y) > 2000)
            return false;
        var bounds = gate.OriginalPlacement.CustomTriggerBounds ?? StageTriggerBounds.CheckpointDefault;
        var dx = (double)(gate.Position.X - ramp.Lip.X);
        var dz = (double)(gate.Position.Z - ramp.Lip.Z);
        var along = dx * (double)ramp.DX + dz * (double)ramp.DZ;
        var lateral = dx * (double)ramp.DZ - dz * (double)ramp.DX;

        return along > 0
               && Math.Abs(lateral) <= bounds.Width * 0.5
               && (ramp.Point.Y < ramp.Lip.Y || ramp.Point.Y <= gate.Position.Y + (fix64)bounds.HalfSize.Y);
    }

    private readonly List<(double Distance, int Index)> _launchOrder = [];

    /// <summary>Indices into the stage's launch candidates, nearest lip first; valid until the next call.</summary>
    private List<(double Distance, int Index)> FindLaunchCandidates(
        BackendCar car,
        double maxDist = 30000,
        bool includeBehind = false
    )
    {
        var result = _launchOrder;
        result.Clear();
        var list = CollectionsMarshal.AsSpan(Nav.ComputeLaunchCandidates());

        for (var i = 0; i < list.Length; i++)
        {
            ref readonly var c = ref list[i];
            var dirX = (double)c.DX;
            var dirZ = (double)c.DZ;
            var dl = Math.Sqrt(dirX * dirX + dirZ * dirZ);

            if (dl < 1e-6)
                continue;
            dirX /= dl;
            dirZ /= dl;
            var relX = (double)(car.Position.X - c.Lip.X);
            var relZ = (double)(car.Position.Z - c.Lip.Z);
            var behind = relX * dirX + relZ * dirZ;

            if (!includeBehind && behind > 1500)
                continue;
            var d = DistXZ(car.Position.X, car.Position.Z, c.Lip.X, c.Lip.Z);
            if (d < maxDist)
                result.Add((d, i));
        }

        result.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        return result;
    }

    private bool TryFindLaunch(
        BackendCar car,
        out (fix64 X, fix64 Y, fix64 Z) lip,
        out LaunchCandidate landing,
        double maxDist = 30000
    )
    {
        var found = FindLaunchCandidates(car, maxDist);

        if (found.Count == 0)
        {
            lip = default;
            landing = default;

            return false;
        }

        landing = Nav.ComputeLaunchCandidates()[found[0].Index];
        lip = landing.Lip;

        return true;
    }

    private bool TryCommitAirGateJump(BackendCar car)
    {
        if (_goalKind != GoalKind.Gate || _jumpActive || _jumpCooldown > 0)
            return false;
        if (Math.Abs((double)_goalY - World.Ground) <= 1200)
            return false;
        (fix64 X, fix64 Y, fix64 Z) lip = default;
        LaunchCandidate landing = default;
        var anyAir = false;
        var launches = Nav.ComputeLaunchCandidates();

        foreach (var (_, index) in FindLaunchCandidates(car))
        {
            var candLanding = launches[index];
            var candLip = candLanding.Lip;
            var dirX = (double)candLanding.DX;
            var dirZ = (double)candLanding.DZ;
            var dl = Math.Sqrt(dirX * dirX + dirZ * dirZ);

            if (dl < 1e-6)
                continue;
            dirX /= dl;
            dirZ /= dl;
            var gateAlong = (double)(_goalX - candLip.X) * dirX + (double)(_goalZ - candLip.Z) * dirZ;

            if (gateAlong < 0 || gateAlong > 12000)
                continue;
            var landAlong = (double)(candLanding.Point.X - candLip.X) * dirX + (double)(candLanding.Point.Z - candLip.Z) * dirZ;

            if (landAlong < gateAlong - 2000)
                continue;
            var behind = (double)(car.Position.X - candLip.X) * dirX + (double)(car.Position.Z - candLip.Z) * dirZ;

            if (behind > 500 || behind < -12000)
                continue;
            var latC = Math.Abs((double)(car.Position.X - candLip.X) * dirZ - (double)(car.Position.Z - candLip.Z) * dirX);

            if (latC > 3000)
                continue;
            var aim = Math.Atan2(dirZ, dirX) * 180 / Math.PI - 90;

            if (Math.Abs(AngleDiff(HeadingDeg(car), aim)) > 25)
                continue;
            if (Math.Abs((double)car.CarPhysics.Speed) < MaxSpeed(car) * 0.85)
                continue;
            var jk2 = NavigationProbe.JumpKey(_stage, car, candLip, candLanding);

            if (NavigationProbe.TryGetCachedJump(_stage, jk2, out var knownA) && !knownA.Success)
                continue;
            lip = candLip;
            landing = candLanding;
            anyAir = true;

            break;
        }

        if (!anyAir)
            return false;
        var jumpKeyA = NavigationProbe.JumpKey(_stage, car, lip, landing);

        if (!NavigationProbe.TryGetCachedJump(_stage, jumpKeyA, out var cachedA) || !cachedA.Success)
        {
            if (_vSession is null || _vSession.Key != jumpKeyA || _vSession.Done)
                _vSession = new NavigationProbe.VJumpSession(_stage, car, lip, landing);

            return false;
        }

        _jumpActive = true;
        _jumpAirborne = false;
        _jumpLip = lip;
        _jumpLanding = landing.Point;
        _jumpLandingOwner = landing.LandingOwnerIndex;
        _jumpCandidate = landing;
        _planToLip = true;
        _hasRoute = false;
        _jumpStunt = cachedA.Stunt;
        _jumpBoost = cachedA.Boost;
        _jumpSustainBoost = cachedA.SustainBoost;
        _jumpAltitudeHold = cachedA.Altitude != 0;
        _jumpAltitude = cachedA.Altitude;
        _jumpSpeedMax = cachedA.Hi;
        _jumpSpeedMin = cachedA.Lo;
        _jumpValidated = true;
        _arcScratch.Clear();
        foreach (var p in cachedA.Arc)
            _arcScratch.Add(p);

        return true;
    }

    private (fix64 X, fix64 Y, fix64 Z) PredictIntercept(
        IReadOnlyList<ClientSidePlayer> players,
        int slot,
        BackendCar tc,
        BackendCar car
    )
    {
        var targetSpaceY = ApproxPosSpaceY(tc);

        if (_attackSlot != slot || !_hasTargetVel)
        {
            _attackSlot = slot;
            _targetPrevX = tc.Position.X;
            _targetPrevZ = tc.Position.Z;
            _targetVelX = 0;
            _targetVelZ = 0;
            _hasTargetVel = true;

            return (tc.Position.X, targetSpaceY, tc.Position.Z);
        }

        var vx = (double)(tc.Position.X - _targetPrevX);
        var vz = (double)(tc.Position.Z - _targetPrevZ);
        var tprof = NavigationProbe.ProfileFor(tc);
        var targetStep = Math.Max(TopSpeed(tc) * Math.Max(tprof.DispPerStat, 0.001), 1.0);
        var stepLen = Math.Sqrt(vx * vx + vz * vz);

        // Bumps and teleports are not travel; a stable velocity keeps the lead point steady.
        if (stepLen > targetStep * 1.5 || stepLen < 0.05)
        {
            vx = 0;
            vz = 0;
        }

        _targetVelX = _targetVelX * 0.65 + vx * 0.35;
        _targetVelZ = _targetVelZ * 0.65 + vz * 0.35;
        _targetPrevX = tc.Position.X;
        _targetPrevZ = tc.Position.Z;
        var prof = NavigationProbe.ProfileFor(car);
        var ourStep = Math.Max(TopSpeed(car) * Math.Max(prof.DispPerStat, 0.001), 1.0);
        var dist = DistXZ(car.Position.X, car.Position.Z, tc.Position.X, tc.Position.Z);
        // Classic lead: aim ahead along the target's travel for the time it takes to halve the gap.
        var leadTicks = Math.Clamp(dist * 0.5 / ourStep, 6.0, 45.0) * _leadScale;
        var leadMax = dist * 0.5;
        var close = Math.Clamp(dist / 2500.0, 0.0, 1.0);
        var lx = _targetVelX * leadTicks * close;
        var lz = _targetVelZ * leadTicks * close;
        var llen = Math.Sqrt(lx * lx + lz * lz);

        if (llen > leadMax && llen > 1e-6)
        {
            lx *= leadMax / llen;
            lz *= leadMax / llen;
        }

        var px = tc.Position.X + (fix64)lx;
        var pz = tc.Position.Z + (fix64)lz;

        if (Nav.HasWallBounds)
        {
            px = fix64.Clamp(px, Nav.WallMinX, Nav.WallMaxX);
            pz = fix64.Clamp(pz, Nav.WallMinZ, Nav.WallMaxZ);
        }

        // The goal must sit on a drivable support near the target's layer, or the grid search
        // spends the whole race exploring a component that can never satisfy it.
        if (Nav.TryGetSupportNear(px, pz, targetSpaceY, out var sup)
            && !sup.Blocked
            && fix64.Abs(sup.Y - targetSpaceY) <= 600)
            return (px, sup.Y, pz);
        if (Nav.TryGetSupportNear(tc.Position.X, tc.Position.Z, targetSpaceY, out sup)
            && !sup.Blocked
            && fix64.Abs(sup.Y - targetSpaceY) <= 600)
            return (tc.Position.X, sup.Y, tc.Position.Z);

        return (tc.Position.X, targetSpaceY, tc.Position.Z);
    }

    private void EnsureLipMap()
    {
        if (_lipRevision == Nav.LaunchRevision)
            return;
        _lipRevision = Nav.LaunchRevision;
        _lipByCell.Clear();

        foreach (var c in Nav.ComputeLaunchCandidates())
        {
            var key = ((long)StageNavigation.CellOf(c.Lip.X) << 32) | (uint)StageNavigation.CellOf(c.Lip.Z);
            _lipByCell[key] = c;
        }
    }

    private double LipBonus(int cx, int cz, double h)
    {
        if (_planToLip || _goalKind != GoalKind.Gate)
            return h;
        if (Math.Abs((double)_goalY - World.Ground) < 1200)
            return h;
        EnsureLipMap();
        var key = ((long)cx << 32) | (uint)cz;

        if (!_lipByCell.TryGetValue(key, out var cand))
            return h;
        var relX = (double)(cand.Point.X - _goalX);
        var relZ = (double)(cand.Point.Z - _goalZ);
        var along = relX * _sGateDirX + relZ * _sGateDirZ;
        var lat = Math.Abs(relX * -_sGateDirZ + relZ * _sGateDirX);

        if (along < -2000 || along > 4000 || lat > 4000 || Math.Abs((double)(cand.Point.Y - _goalY)) > 1200)
            return h;

        return Math.Max(0, h * 0.25);
    }

    private fix64 _sHeurGoalX, _sHeurGoalZ, _sHeurGoalY;

    private double Heuristic(int cx, int cz, BackendCar car)
    {
        ref var cell = ref _sCells.Slot(cx, cz);

        if (cell.HeuristicEpoch == _sHeurEpoch)
        {
            if (_sHeurGoalX == _goalX && _sHeurGoalZ == _goalZ && _sHeurGoalY == _goalY)
                return cell.Heuristic;
            _sHeurEpoch++;
            _sHeurGoalX = _goalX;
            _sHeurGoalZ = _goalZ;
            _sHeurGoalY = _goalY;
        }

        cell.Heuristic = HeuristicUncached(cx, cz, car);
        cell.HeuristicEpoch = _sHeurEpoch;

        return cell.Heuristic;
    }

    private double HeuristicUncached(int cx, int cz, BackendCar car)
    {
        var gx = _planToLip ? _jumpLip.X : _goalX;
        var gz = _planToLip ? _jumpLip.Z : _goalZ;
        var px = (double)StageNavigation.CellCenter(cx);
        var pz = (double)StageNavigation.CellCenter(cz);

        if (_portalWps.Count > 1 && _longSearch && _tick >= _avoidUntil)
        {
            var best = double.MaxValue;

            for (var i = 1; _portalWps.Count > i; i++)
            {
                var ax2 = (double)_portalWps[i - 1].X;
                var az2 = (double)_portalWps[i - 1].Z;
                var bx2 = (double)_portalWps[i].X;
                var bz2 = (double)_portalWps[i].Z;
                var vx2 = bx2 - ax2;
                var vz2 = bz2 - az2;
                var len22 = vx2 * vx2 + vz2 * vz2;
                var tt2 = len22 > 0 ? Math.Clamp(((px - ax2) * vx2 + (pz - az2) * vz2) / len22, 0, 1) : 0;
                var dxp2 = px - (ax2 + vx2 * tt2);
                var dzp2 = pz - (az2 + vz2 * tt2);
                var perp2 = Math.Sqrt(dxp2 * dxp2 + dzp2 * dzp2);
                var rem2 = _portalCum[^1] - (_portalCum[i - 1] + tt2 * Math.Sqrt(len22));
                var tot2 = perp2 + rem2;
                if (best > tot2)
                    best = tot2;
            }

            if (double.MaxValue > best)
                return LipBonus(cx, cz, best * _heurW);
        }

        var dx = px - (double)gx;
        var dz = pz - (double)gz;

        return LipBonus(cx, cz, Math.Sqrt(dx * dx + dz * dz) * _heurW);
    }

    private bool CornerBlocked(int cx, int cz, int dx, int dz, fix64 curY)
        => !CellNearY(cx + dx, cz, curY) || !CellNearY(cx, cz + dz, curY);

    private bool SurfaceAt(BackendCar car, fix64 x, fix64 z)
    {
        var sups = Nav.TryGetCachedSupports(StageNavigation.CellOf(x), StageNavigation.CellOf(z));

        if (sups is null)
            return true;
        var y = ApproxPosSpaceY(car);

        foreach (var s in sups)
            if (!s.Blocked && fix64.Abs(s.Y - y) <= 300)
                return true;

        return false;
    }

    private static readonly (int Dx, int Dz, double W)[] ClearanceDirs =
    [
        (1, 0, 1.0), (-1, 0, 1.0), (0, 1, 1.0), (0, -1, 1.0),
        (2, 0, 0.5), (-2, 0, 0.5), (0, 2, 0.5), (0, -2, 0.5)
    ];

    private double ClearanceCost(int cx, int cz, fix64 y)
    {
        var bad = 0.0;

        foreach (var (dx, dz, w) in ClearanceDirs)
        {
            var sups = SearchCachedSupports(cx + dx, cz + dz);

            if (sups is null)
                continue;
            var ok = false;

            foreach (ref readonly var s in CollectionsMarshal.AsSpan(sups))
            {
                if (!s.Blocked && fix64.Abs(s.Y - y) <= 300)
                {
                    ok = true;

                    break;
                }
            }

            if (!ok)
                bad += w;
        }

        return 1.0 + bad * 0.2;
    }

    private bool CellNearY(int cx, int cz, fix64 curY)
    {
        var supports = SearchCachedSupports(cx, cz);

        if (supports is null)
            return true;

        foreach (ref readonly var s in CollectionsMarshal.AsSpan(supports))
            if (!s.Blocked && fix64.Abs(s.Y - curY) <= 420)
                return true;

        return false;
    }

    private bool TryPlan(BackendCar car, NavigationIntent intent)
    {
        _status = NavigationStatus.Driving;
        if (!_preplanMode
            && !_jumpActive
            && _jumpCooldown <= 0
            && !intent.Wasting
            && _goalKind == GoalKind.Gate
            && Math.Abs((double)_goalY - World.Ground) <= 1200)
            TryCommitJump(car);

        if (TryUseCachedGateRoute(car, intent))
        {
            _portalWork = null;

            return true;
        }

        var startCx = StageNavigation.CellOf(car.Position.X);
        var startCz = StageNavigation.CellOf(car.Position.Z);
        var key = SearchKeyOf();

        if (_portalWork is { } pending)
        {
            if (pending.Key != key || pending.Revision != Nav.Revision || _tick < _avoidUntil || _recoverActive)
                _portalWork = null;
            else if (AdvancePortalRoute(car))
                return true;
            else if (_portalWork is not null)
            {
                // The failed search's own retry waits until this has run its course.
                _retryTick = _tick + 2;

                return false;
            }
        }

        if (_sKey == key
            && _sFinished
            && _unreachable
            && _tick < _retryTick
            && _routeRevision == Nav.Revision)
            return false;
        if (_sKey != key || _sFinished)
            InitSearch(car, startCx, startCz);

        return TryPlanSlice(car, intent);
    }

    /// <summary>The air checkpoint this jump was validated through, while the car still owes it.</summary>
    private StageObject? PendingAirGate(BackendCar car)
    {
        var dx = (double)_jumpCandidate.DX;
        var dz = (double)_jumpCandidate.DZ;
        var len = Math.Sqrt(dx * dx + dz * dz);

        if (len < 1e-6)
            return null;
        var gate = NavigationProbe.VJumpSession.FindAirGate(_stage, _jumpLip, _jumpCandidate, dx / len, dz / len);

        return gate is not null
               && car.CurrentCheckpoint < _stage.Checkpoints.Count
               && ReferenceEquals(
                   _stage.Checkpoints[car.CurrentCheckpoint],
                   gate
               )
            ? gate
            : null;
    }

    private bool BarrierBetween(fix64 x, fix64 z, fix64 endX, fix64 endZ, fix64 y, bool probe = false)
    {
        var dx = (double)(endX - x);
        var dz = (double)(endZ - z);
        var steps = Math.Max(1, (int)(Math.Sqrt(dx * dx + dz * dz) / (StageNavigation.CellSize / 2)));

        for (var i = 1; i < steps; i++)
        {
            var blocked = false;
            var open = false;

            var px = x + (fix64)(dx * i / steps);
            var pz = z + (fix64)(dz * i / steps);

            // Cached cells change how far later searches get, so a check that can do without leaves none behind.
            foreach (var support in probe
                ? Nav.ProbeSupportsAt(px, pz)
                : Nav.GetSupports(StageNavigation.CellOf(px), StageNavigation.CellOf(pz)))
            {
                if (fix64.Abs(support.Y - y) > 300)
                    continue;
                blocked |= support.Blocked;
                open |= !support.Blocked;
            }

            if (blocked && !open)
                return true;
        }

        return false;
    }

    private bool TryUseCachedGateRoute(BackendCar car, NavigationIntent intent)
    {
        if (_goalKind != GoalKind.Gate || intent.Wasting || _recoverActive || _jumpActive)
            return false;
        if (_planToLip && (!_joinPlanActive || !_joinViaGateRoute || _joinPlanLip != _jumpLip))
            return false;
        var routes = Nav.GateRoutes;

        if (routes is null || _goalIndex < 0 || _goalIndex >= routes.Length)
            return false;
        var cached = routes[_goalIndex];

        if (cached.Count < 2 || _stage.Checkpoints.Count == 0)
            return false;
        // The projection is the fallback when no further point has a safe connector.
        var minIndex = 0;
        var rejoining = _cachedGate == _goalIndex && _cachedGateTotal == _goalTotalCheckpoint;

        if (rejoining)
        {
            // _route[k >= 1] is cached[_cachedBase + k - 1] while the route is still the joined one.
            var stillJoined = _hasRoute && _route.Count == cached.Count - _cachedBase + 1 && _route[^1] == cached[^1];
            minIndex = stillJoined ? _cachedBase + Math.Max(0, _progressSeg - 1) : _cachedBase;
        }

        minIndex = Math.Clamp(minIndex, 0, cached.Count - 2);

        if (!Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var curSup) || curSup.Blocked)
            return false;
        var nearest = minIndex;
        var best = double.MaxValue;
        var px = (double)car.Position.X;
        var pz = (double)car.Position.Z;

        for (var i = minIndex; i < cached.Count - 1; i++)
        {
            var ax = (double)cached[i].X;
            var az = (double)cached[i].Z;
            var vx = (double)cached[i + 1].X - ax;
            var vz = (double)cached[i + 1].Z - az;
            var len2 = vx * vx + vz * vz;
            var t = len2 <= 0 ? 1 : Math.Clamp(((px - ax) * vx + (pz - az) * vz) / len2, 0, 1);
            var cx = ax + vx * t - px;
            var cz = az + vz * t - pz;
            var d = Math.Sqrt(cx * cx + cz * cz);
            // A point at another height (a deck gate above a car that landed short) is not where the car is.
            var join = t > 0 ? i + 1 : i;
            if (Math.Abs((double)(curSup.Y - cached[join].Y)) > 600)
                join = i + 1;

            if (d < best && Math.Abs((double)(curSup.Y - cached[join].Y)) <= 600)
            {
                best = d;
                nearest = join;
            }
        }

        if (best > 8000)
            return false;
        var connected = false;

        if (rejoining
            && !_gateMissed
            && fix64.Abs(_goalY - World.Ground) <= 100
            && fix64.Abs(curSup.Y - World.Ground) <= 100)
        {
            // Search in remaining-route order, without bypassing a change of layer.
            var last = cached.Count - 1;

            for (var i = nearest; i <= last; i++)
            {
                if (fix64.Abs(cached[i].Y - curSup.Y) > 100)
                {
                    last = i - 1;

                    break;
                }
            }

            var wideRejoin = LapHasAircheck
                ? car.Stats.Airs < (fix64)0.5
                : car.Stats.Grip <= (fix64)20 && Math.Abs((double)car.Stats.Swits[2]) <= 285;
            var radius = car.CarPhysics.Power < 75 && !wideRejoin ? 3500 : 8000;
            var attempts = 0;

            for (var i = last; i > nearest && attempts < 8; i--)
            {
                var point = cached[i];
                var dx = (double)point.X - px;
                var dz = (double)point.Z - pz;

                if (dx * dx + dz * dz > radius * radius)
                    continue;
                attempts++;
                var nose = car.CarPhysics.NoseDirection;
                var noseLen = Math.Sqrt((double)nose.X * (double)nose.X + (double)nose.Z * (double)nose.Z);
                var align = noseLen > 0.01
                    ? (dx * (double)nose.X + dz * (double)nose.Z) / (Math.Sqrt(dx * dx + dz * dz) * noseLen)
                    : 1;

                var straightDist = Math.Sqrt(dx * dx + dz * dz);

                if (car.CarPhysics.Power < 75
                    && wideRejoin
                    && straightDist > 3500.0
                    && align < -0.3
                    && (nearest * 2 < last || car.Stats.Grip >= (fix64)19))
                    continue;

                if (!ClearRunoff(car.Position.X, car.Position.Z, point.X, point.Z, curSup.Y, car.MaxRadius))
                    continue;
                nearest = i;
                connected = true;

                break;
            }
        }

        if (!connected && (best > 3500 || nearest == cached.Count - 1))
        {
            var join = cached[nearest];

            if (_gateMissed
                || fix64.Abs(join.Y - curSup.Y) > 100
                || fix64.Abs(_goalY - World.Ground) > 100
                || !ClearRunoff(car.Position.X, car.Position.Z, join.X, join.Z, curSup.Y, car.MaxRadius))
                return false;
        }

        // Beside the road, the nearest point can be on the far side of a barrier; the search knows the way round.
        if (!connected
            && curSup.OwnerIndex < 0
            && BarrierBetween(car.Position.X, car.Position.Z, cached[nearest].X, cached[nearest].Z, curSup.Y))
            return false;

        _route = [(car.Position.X, curSup.Y, car.Position.Z)];
        for (var i = nearest; i < cached.Count; i++)
            _route.Add(cached[i]);
        _progressSeg = 0;
        _cachedGate = _goalIndex;
        _cachedGateTotal = _goalTotalCheckpoint;
        _cachedBase = nearest;
        _hasRoute = true;
        _unreachable = false;
        _status = NavigationStatus.Driving;
        _routeRevision = Nav.Revision;
        _sFinished = true;
        _routeCost = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ);

        return true;
    }

    private void InitSearch(BackendCar car, int startCx, int startCz)
    {
        _searchStarts++;
        _heurW = 2.0;
        if (_recoverActive)
            _heurW = 3.0;
        _groundPenalty = 0.0;
        if (Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var startSup)
            && startSup.OwnerIndex >= 0)
            _groundPenalty = 1.5;
        _longSearch = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) > 30000;
        _sGateDirX = 0;
        _sGateDirZ = 1;
        _sGateOutX = 0;
        _sGateOutZ = 1;

        if (_goalKind == GoalKind.Gate && _stage.Checkpoints.Count > 0)
        {
            var count = _stage.Checkpoints.Count;
            var gate = _stage.Checkpoints[_goalIndex];
            var prev = _stage.Checkpoints[(_goalIndex - 1 + count) % count];
            var dx = (double)(gate.Position.X - prev.Position.X);
            var dz = (double)(gate.Position.Z - prev.Position.Z);
            _sGatePrevX = prev.Position.X;
            _sGatePrevZ = prev.Position.Z;
            var len = Math.Sqrt(dx * dx + dz * dz);

            if (len >= 1000)
            {
                _sGateDirX = dx / len;
                _sGateDirZ = dz / len;
            }

            var next = _stage.Checkpoints[(_goalIndex + 1) % count];
            var odx = (double)(next.Position.X - gate.Position.X);
            var odz = (double)(next.Position.Z - gate.Position.Z);
            var olen = Math.Sqrt(odx * odx + odz * odz);

            if (olen < 1000)
            {
                odx = _sGateDirX;
                odz = _sGateDirZ;
                olen = 1;
            }

            if (olen > 1e-6)
            {
                _sGateOutX = odx / olen;
                _sGateOutZ = odz / olen;
            }
        }

        _sOpen ??= new PriorityQueue<NodeKey, double>();
        _sOpen.Clear();
        _sCells.Clear();
        _sExpansions = 0;
        _sStartX = StageNavigation.CellCenter(startCx);
        _sStartZ = StageNavigation.CellCenter(startCz);
        var startSupports = Nav.ProbeSupportsAt(car.Position.X, car.Position.Z);
        var anyFreeStart = false;

        foreach (var s in startSupports)

            if (!s.Blocked)
            {
                anyFreeStart = true;

                break;
            }

        if (!anyFreeStart)
            startSupports = Nav.GetSupports(startCx, startCz);
        var approxY0 = ApproxPosSpaceY(car);
        var startOk0 = false;

        foreach (var s0 in startSupports)
        {
            if (!s0.Blocked && Math.Abs((double)(s0.Y - approxY0)) <= 600)
            {
                startOk0 = true;

                break;
            }
        }

        if (!startOk0)
        {
            foreach (var rr in new[] { 300, 600, 1000, 1600 })
            {
                var foundRing = false;

                for (var a8 = 0; a8 < 8; a8++)
                {
                    var ang = a8 * Math.PI / 4;
                    var px = car.Position.X + (fix64)(Math.Cos(ang) * rr);
                    var pz = car.Position.Z + (fix64)(Math.Sin(ang) * rr);
                    var ringSupports = Nav.ProbeSupportsAt(px, pz);

                    foreach (var s in ringSupports)
                    {
                        if (!s.Blocked && Math.Abs((double)(s.Y - approxY0)) <= 600)
                        {
                            startSupports = ringSupports;
                            startCx = StageNavigation.CellOf(px);
                            startCz = StageNavigation.CellOf(pz);
                            foundRing = true;

                            break;
                        }
                    }

                    if (foundRing)
                        break;
                }

                if (foundRing)
                    break;
            }
        }

        var startY = ApproxPosSpaceY(car);
        NavSupport? startSupport = null;
        var bestD = fix64.MaxValue;
        NavSupport? blockedSupport = null;
        var bestBlockedD = fix64.MaxValue;

        foreach (var s in startSupports)
        {
            var d = fix64.Abs(s.Y - startY);

            if (s.Blocked)
            {
                if (d < bestBlockedD)
                {
                    bestBlockedD = d;
                    blockedSupport = s;
                }

                continue;
            }

            if (d < bestD)
            {
                bestD = d;
                startSupport = s;
            }
        }

        if (bestD > 150 && blockedSupport is not null && bestBlockedD < bestD)
            startSupport = blockedSupport;
        startSupport ??= startSupports[0];
        var goalX = _planToLip ? _jumpLip.X : _goalX;
        var goalZ = _planToLip ? _jumpLip.Z : _goalZ;
        var goalY = _planToLip ? _jumpLip.Y : _goalY;
        var gdx = _sGateDirX;
        var gdz = _sGateDirZ;
        var isGate = _goalKind == GoalKind.Gate && _stage.Checkpoints.Count > 0;
        var airGate = false;

        if (isGate)
        {
            airGate = Math.Abs((double)goalY - World.Ground) > 1200;
            if (!airGate && Nav.TryGetSupportNear(goalX, goalZ, goalY, out var gs))
                airGate = Math.Abs((double)(gs.Y - goalY)) > 1200;
        }

        _sStaging = false;
        _sGoalTest = nk =>
        {
            var nx = StageNavigation.CellCenter(nk.Cx);
            var nz = StageNavigation.CellCenter(nk.Cz);
            var ny = nk.Yq * 50;
            // Read the live goal so a moving intercept target does not stale the running search.
            var liveGx = _planToLip ? _jumpLip.X : _goalX;
            var liveGz = _planToLip ? _jumpLip.Z : _goalZ;
            var liveGy = _planToLip ? _jumpLip.Y : _goalY;

            if (isGate)
            {
                var ddx = (double)(nx - liveGx);
                var ddz = (double)(nz - liveGz);
                var along = ddx * gdx + ddz * gdz;
                var lat = Math.Abs(ddx * -gdz + ddz * gdx);

                return along >= -200
                       && along <= 1800
                       && lat <= 2800
                       && Math.Abs((double)(ny - liveGy)) <= 900
                       && (airGate || !BarrierBetween(nx, nz, liveGx, liveGz, ny));
            }

            var ddx2 = (double)(nx - liveGx);
            var ddz2 = (double)(nz - liveGz);
            var tol = _planToLip ? 500 : 700;

            return Math.Sqrt(ddx2 * ddx2 + ddz2 * ddz2) <= tol && Math.Abs((double)(ny - liveGy)) <= 600;
        };
        _sHeurGoalX = _goalX;
        _sHeurGoalZ = _goalZ;
        _sHeurGoalY = _goalY;
        var startKey = new NodeKey(startCx, startCz, (int)(startSupport.Value.Y / 50));
        SetNode(startKey, default);
        _sOpen.Enqueue(startKey, Heuristic(startCx, startCz, car));
        _sKey = SearchKeyOf();
        var pkey = SearchKeyText(_sKey)
                   + "|"
                   + Nav.Revision
                   + "|"
                   + (int)(goalX / 100)
                   + "|"
                   + (int)(goalZ / 100)
                   + "|"
                   + (int)(goalY / 100);

        if (_portalKey != pkey)
        {
            _portalWps = [];
            _portalCum = [];

            if (Nav.Regions.FindPath(
                (double)car.Position.X,
                (double)car.Position.Z,
                (double)ApproxPosSpaceY(car),
                (double)goalX,
                (double)goalZ,
                (double)goalY,
                (double)car.MaxRadius,
                48,
                out var pwps,
                allowUncached: false
            )
                && pwps.Count > 1)
            {
                _portalWps = pwps;
                _portalKey = pkey;
                var acc = 0.0;
                _portalCum.Add(0);

                for (var i = 1; pwps.Count > i; i++)
                {
                    acc += DistXZ(pwps[i - 1].X, pwps[i - 1].Z, pwps[i].X, pwps[i].Z);
                    _portalCum.Add(acc);
                }
            }
        }

        _sFinished = false;
        _sPlanTick = _tick;
        _sIsPreplan = _preplanMode;
    }

    private const int LegExpansionLimit = 4096;
    private const int LegExpansionsPerTick = 300;

    /// <summary>A portal route being refined into cells, one leg at a time over several ticks.</summary>
    private sealed class PortalWork
    {
        public required SearchKey Key;
        public required long Revision;
        public required List<(fix64 X, fix64 Y, fix64 Z)> Stops;
        public readonly List<(fix64 X, fix64 Y, fix64 Z)> Refined = [];
        public int Leg;
        public bool LegStarted;
        public int Expansions;
        public readonly PriorityQueue<NodeKey, double> Open = new();
        public readonly Dictionary<NodeKey, NodeKey> Came = [];
        public readonly Dictionary<NodeKey, double> Cost = [];
    }

    private PortalWork? _portalWork;

    /// <summary>Continues the current leg; null while it needs more ticks, empty when there is no way through.</summary>
    private List<(fix64 X, fix64 Y, fix64 Z)>? AdvanceCellLeg(BackendCar car, PortalWork work, ref int budget)
    {
        var (sx, sy, sz) = work.Stops[work.Leg];
        var (gx, gy, gz) = work.Stops[work.Leg + 1];
        var gcx = StageNavigation.CellOf(gx);
        var gcz = StageNavigation.CellOf(gz);
        var open = work.Open;
        var came = work.Came;
        var gs = work.Cost;
        double H(int cx, int cz) => DistXZ(StageNavigation.CellCenter(cx), StageNavigation.CellCenter(cz), gx, gz);

        if (!work.LegStarted)
        {
            work.LegStarted = true;
            work.Expansions = 0;
            open.Clear();
            came.Clear();
            gs.Clear();
            var start = new NodeKey(StageNavigation.CellOf(sx), StageNavigation.CellOf(sz), (int)(sy / 50));
            gs[start] = 0;
            open.Enqueue(start, H(start.Cx, start.Cz));
        }

        NodeKey? found = null;

        while (open.Count > 0)
        {
            if (work.Expansions >= LegExpansionLimit)
                break;

            if (budget <= 0)
                return null;

            if (!open.TryDequeue(out var cur, out var curP))
                break;

            if (!gs.TryGetValue(cur, out var curG))
                continue;
            if (curP > curG + H(cur.Cx, cur.Cz) + 0.01)
                continue;
            work.Expansions++;
            budget--;
            var curY = cur.Yq * 50;

            if (cur.Cx == gcx && cur.Cz == gcz && 600 >= Math.Abs(curY - (double)gy))
            {
                found = cur;

                break;
            }

            var supports = SearchSupports(cur.Cx, cur.Cz);
            var curOwner = -999;

            foreach (var cs in supports)

                if (!cs.Blocked && cs.HeightStep == cur.Yq)
                {
                    curOwner = cs.OwnerIndex;

                    break;
                }

            for (var dx = -1; dx <= 1; dx++)

            for (var dz = -1; dz <= 1; dz++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                var ncx = cur.Cx + dx;
                var ncz = cur.Cz + dz;

                if (dx != 0 && dz != 0 && CornerBlocked(cur.Cx, cur.Cz, dx, dz, curY))
                    continue;
                var nsupports = Nav.GetSupports(ncx, ncz);

                if (_tick < _avoidUntil)
                {
                    var cdxL = (double)(StageNavigation.CellCenter(ncx) - _avoidX);
                    var cdzL = (double)(StageNavigation.CellCenter(ncz) - _avoidZ);
                    var avoidRl = Math.Max(Math.Clamp(car.MaxRadius * 0.5, 300, 900), _avoidRadius);

                    if (avoidRl * avoidRl > cdxL * cdxL + cdzL * cdzL && cdxL * _avoidDirX + cdzL * _avoidDirZ > 0)
                        continue;
                }

                foreach (var ns in nsupports)
                {
                    if (ns.Blocked || fix64.Abs(ns.Y - curY) > 300)
                        continue;
                    var nKey = new NodeKey(ncx, ncz, ns.HeightStep);
                    var stepLen = dx != 0 && dz != 0 ? 141.4 : 100.0;
                    var slopeDelta = (double)fix64.Abs(ns.Y - curY);
                    var slopeCost = slopeDelta > 250 ? 1.0 + (slopeDelta / 250.0) * (slopeDelta / 250.0) * 0.6 : 1.0
                                                                                                                 + slopeDelta
                                                                                                                 / 2000.0;

                    // Clearance only adds cost, so a node already reached cheaper than this needs no probing.
                    if (gs.TryGetValue(nKey, out var known)
                        && known <= curG + stepLen * ns.TravelCost * slopeCost / Math.Max((double)ns.Grip, 0.05))
                        continue;
                    if (Nav.ClimbsFace(
                        StageNavigation.CellCenter(cur.Cx),
                        StageNavigation.CellCenter(cur.Cz),
                        curY,
                        StageNavigation.CellCenter(ncx),
                        StageNavigation.CellCenter(ncz),
                        ns.Y
                    ))
                        continue;
                    if (ns.OwnerIndex != curOwner
                        && !Nav.StepClear(
                            StageNavigation.CellCenter(cur.Cx),
                            StageNavigation.CellCenter(cur.Cz),
                            curY,
                            StageNavigation.CellCenter(ncx),
                            StageNavigation.CellCenter(ncz),
                            ns.Y
                        ))
                        continue;
                    var ng = curG
                             + stepLen * ns.TravelCost * slopeCost * ClearanceCost(ncx, ncz, ns.Y)
                             / Math
                        .Max((double)ns.Grip, 0.05);
                    if (ns.OwnerIndex < 0)
                        ng += stepLen * _groundPenalty;

                    if (gs.TryGetValue(nKey, out var old) && old <= ng)
                        continue;
                    gs[nKey] = ng;
                    came[nKey] = cur;
                    open.Enqueue(nKey, ng + H(ncx, ncz));
                }
            }
        }

        if (found is null)
            return [];
        var path = new List<NodeKey>();
        var node = found.Value;
        path.Add(node);

        while (came.TryGetValue(node, out var prevN))
        {
            node = prevN;
            path.Add(node);
        }

        path.Reverse();

        return SmoothRoute(path, car);
    }

    private bool TryPortalRoute(BackendCar car)
    {
        _portalWork = null;

        if (_portalWps.Count < 2 || _tick < _avoidUntil || _recoverActive)
            return false;
        var stops = new List<(fix64 X, fix64 Y, fix64 Z)>(_portalWps.Count + 1)
        {
            (car.Position.X, ApproxPosSpaceY(car), car.Position.Z)
        };
        stops.AddRange(_portalWps.Skip(1));
        stops.Add(_planToLip ? _jumpLip : (_goalX, _goalY, _goalZ));
        _portalWork = new PortalWork { Key = _sKey, Revision = Nav.Revision, Stops = stops };
        _portalWork.Refined.Add(stops[0]);

        return AdvancePortalRoute(car);
    }

    /// <summary>Refines the pending portal route a little further; true once it is the car's route.</summary>
    private bool AdvancePortalRoute(BackendCar car)
    {
        var work = _portalWork!;
        var budget = LegExpansionsPerTick;

        while (work.Leg < work.Stops.Count - 1)
        {
            if (AdvanceCellLeg(car, work, ref budget) is not { } leg)
                return false;

            if (leg.Count == 0)
            {
                _portalWork = null;

                return false;
            }

            for (var j = 1; leg.Count > j; j++)
                work.Refined.Add(leg[j]);
            work.Leg++;
            work.LegStarted = false;
        }

        _portalWork = null;
        _route = work.Refined;
        _progressSeg = 0;
        _hasRoute = true;
        _unreachable = false;
        _status = NavigationStatus.Driving;
        _routeRevision = Nav.Revision;
        _sFinished = true;

        return true;
    }

    private bool TryPlanSlice(BackendCar car, NavigationIntent intent)
    {
        var open = _sOpen!;
        // A car lost behind a wall may need tens of thousands of cells; at the moving pace it drives off meanwhile.
        var stationary = Math.Abs((double)car.CarPhysics.Speed) < 50
                         || !_hasRoute && (_searchGrowth > 1 || _sExpansions > 1200);
        var interceptGoal = _goalKind == GoalKind.Intercept;
        var expLimit = stationary ? 600 : 120;
        var cellLimit = stationary ? 64 : 16;
        var workLimit = stationary ? 10000 : 1200;

        if (interceptGoal)
        {
            expLimit = stationary ? 120 : 40;
            cellLimit = stationary ? 10 : 4;
            workLimit = stationary ? 2000 : 400;
        }

        var builtBefore = Nav.CellsBuilt;
        var workBefore = Nav.WorkUnits;
        var sliceExpansions = 0;
        NodeKey? found = null;
        var boundsMargin = Nav.HasWallBounds ? 0 : 60;
        var minCx = StageNavigation.CellOf(Nav.MinX) - boundsMargin;
        var maxCx = StageNavigation.CellOf(Nav.MaxX) + boundsMargin;
        var minCz = StageNavigation.CellOf(Nav.MinZ) - boundsMargin;
        var maxCz = StageNavigation.CellOf(Nav.MaxZ) + boundsMargin;
        var avoidR = Math.Clamp(car.MaxRadius * 0.5, 300, 900);
        var bx0 = StageNavigation.CellOf(Nav.MinX) + 10;
        var bx1 = StageNavigation.CellOf(Nav.MaxX) - 10;
        var bz0 = StageNavigation.CellOf(Nav.MinZ) + 10;
        var bz1 = StageNavigation.CellOf(Nav.MaxZ) - 10;
        if (_tick < _avoidUntil)
            avoidR = Math.Max(avoidR, _avoidRadius);

        while (open.Count > 0)
        {
            if (_sExpansions
                > (interceptGoal
                    ? 40000
                    : (int)Math.Clamp(
                        DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) / StageNavigation.CellSize * 40.0,
                        5000,
                        60000
                    )
                      * _searchGrowth))
            {
                if (_goalKind == GoalKind.Gate && !_preplanMode)
                    _searchGrowth = Math.Min(_searchGrowth * 2, 16);

                if (_goalKind == GoalKind.Intercept)
                {
                    _sFinished = true;
                    _unreachable = true;
                    _unreachableReason = "intercept route";
                    _retryTick = _tick + 120;
                    _routeRevision = Nav.Revision;
                    _hasRoute = false;
                    _status = NavigationStatus.Driving;

                    return false;
                }

                _sFinished = true;
                _wpActive = false;

                if (_goalKind == GoalKind.Point && _goalIndex == -5)
                {
                    _wpSuppGate = _wpGate;
                    _wpSuppTotal = _wpTotal;
                }

                _unreachable = true;
                _unreachableReason = "no ground route";
                _retryTick = _tick + 30;
                _routeRevision = Nav.Revision;

                if (TryPortalRoute(car))
                    return true;
                _status = NavigationStatus.Unreachable;
                _hasRoute = false;

                return false;
            }

            if (sliceExpansions >= expLimit || Nav.CellsBuilt - builtBefore > cellLimit || Nav.WorkUnits - workBefore > workLimit)
            {
                _unreachable = true;
                _unreachableReason = "building";
                _retryTick = _tick + 1;
                _status = NavigationStatus.Building;

                return false;
            }

            if (!open.TryDequeue(out var cur, out var curPrio))
                break;

            var curG = FindNode(cur).Cost;

            if (curPrio > curG + Heuristic(cur.Cx, cur.Cz, car) + 0.01)
                continue;
            sliceExpansions++;
            _sExpansions++;
            var curY = cur.Yq * 50;

            if (_sGoalTest is not null && _sGoalTest(cur))
            {
                found = cur;

                break;
            }

            var supports = SearchSupports(cur.Cx, cur.Cz);
            var curOwner = -999;

            foreach (var cs in supports)
            {
                if (!cs.Blocked && cs.HeightStep == cur.Yq)
                {
                    curOwner = cs.OwnerIndex;

                    break;
                }
            }

            var nodeClear = ClearanceCost(cur.Cx, cur.Cz, curY);

            for (var dx = -1; dx <= 1; dx++)

            for (var dz = -1; dz <= 1; dz++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                var ncx = cur.Cx + dx;
                var ncz = cur.Cz + dz;

                if (ncx < minCx || ncx > maxCx || ncz < minCz || ncz > maxCz)
                    continue;
                if (dx != 0 && dz != 0 && CornerBlocked(cur.Cx, cur.Cz, dx, dz, curY))
                    continue;

                foreach (ref readonly var ns in CollectionsMarshal.AsSpan(SearchSupports(ncx, ncz)))
                {
                    if (ns.Blocked || fix64.Abs(ns.Y - curY) > 300)
                        continue;
                    var nKey = new NodeKey(ncx, ncz, ns.HeightStep);
                    ref var reached = ref FindNode(nKey);

                    // Every step costs something, so a node cheaper than this one is out without working out how much.
                    if (!Unsafe.IsNullRef(ref reached) && reached.Cost <= curG)
                        continue;
                    var stepLen = (dx != 0 && dz != 0) ? 141.4 : 100.0;
                    var hazardCost = ns.TravelCost;
                    var slopeDelta = (double)fix64.Abs(ns.Y - curY);
                    var slopeCost = slopeDelta > 250 ? 1.0 + (slopeDelta / 250.0) * (slopeDelta / 250.0) * 0.6 : 1.0
                                                                                                                 + slopeDelta
                                                                                                                 / 2000.0;

                    if (_tick < _avoidUntil)
                    {
                        var cdx = (double)(StageNavigation.CellCenter(ncx) - _avoidX);
                        var cdz = (double)(StageNavigation.CellCenter(ncz) - _avoidZ);

                        if (cdx * cdx + cdz * cdz < avoidR * avoidR && cdx * _avoidDirX + cdz * _avoidDirZ > 0)
                            continue;
                    }

                    var ng = curG
                             + stepLen * hazardCost * slopeCost * nodeClear
                             / Math.Max(
                                 (double)ns.Grip,
                                 0.05
                             );
                    if (ns.OwnerIndex < 0)
                        ng += stepLen * _groundPenalty;
                    if (ncx < bx0 || ncx > bx1 || ncz < bz0 || ncz > bz1)
                        ng *= 1.35;
                    else if (ncx < bx0 + 10 || ncx > bx1 - 10 || ncz < bz0 + 10 || ncz > bz1 - 10)
                        ng *= 1.05;

                    if (!Unsafe.IsNullRef(ref reached) && reached.Cost <= ng)
                        continue;

                    // Probed last: most neighbours are already reached more cheaply.
                    if (Nav.ClimbsFace(
                        StageNavigation.CellCenter(cur.Cx),
                        StageNavigation.CellCenter(cur.Cz),
                        curY,
                        StageNavigation.CellCenter(ncx),
                        StageNavigation.CellCenter(ncz),
                        ns.Y
                    ))
                        continue;
                    if (ns.OwnerIndex != curOwner
                        && !Nav.StepClear(
                            StageNavigation.CellCenter(cur.Cx),
                            StageNavigation.CellCenter(cur.Cz),
                            curY,
                            StageNavigation.CellCenter(ncx),
                            StageNavigation.CellCenter(ncz),
                            ns.Y
                        ))
                        continue;
                    SetNode(nKey, new NodeState { Cost = ng, Previous = cur, HasPrevious = true });
                    open.Enqueue(nKey, ng + Heuristic(ncx, ncz, car));
                }
            }

            if (_jumpCooldown <= 0 && !intent.Wasting)
            {
                if (TryAirStep(cur, curY, car, open, ref found))
                {
                    if (found is not null)
                        break;
                }
            }
        }

        if (found is null)
        {
            if (_goalKind == GoalKind.Intercept)
            {
                _sFinished = true;
                _unreachable = true;
                _unreachableReason = "intercept route";
                _retryTick = _tick + 120;
                _routeRevision = Nav.Revision;
                _hasRoute = false;
                _status = NavigationStatus.Driving;

                return false;
            }

            _sFinished = true;
            _wpActive = false;

            if (_goalKind == GoalKind.Point && _goalIndex == -5)
            {
                _wpSuppGate = _wpGate;
                _wpSuppTotal = _wpTotal;
            }

            _unreachable = true;
            _unreachableReason = "no ground route";
            _retryTick = _tick + 30;
            _avoidUntil = 0;
            _routeRevision = Nav.Revision;

            if (TryPortalRoute(car))
                return true;
            _status = NavigationStatus.Unreachable;
            _hasRoute = false;

            return false;
        }

        var path = new List<NodeKey>();
        var node = found.Value;
        path.Add(node);

        while (FindNode(node) is { HasPrevious: true, Previous: var previous })
        {
            node = previous;
            path.Add(node);
        }

        path.Reverse();
        _route = SmoothRoute(path, car);

        if (_planToLip && _jumpActive && _route.Count > 2)
        {
            var jdxS = (double)(_jumpLanding.X - _jumpLip.X);
            var jdzS = (double)(_jumpLanding.Z - _jumpLip.Z);
            var jlS = Math.Sqrt(jdxS * jdxS + jdzS * jdzS);

            if (jlS > 1)
            {
                var jfxS = jdxS / jlS;
                var jfzS = jdzS / jlS;

                for (var i = 1; i < _route.Count - 1; i++)
                {
                    var p = _route[i];
                    var relX = (double)(p.X - _jumpLip.X);
                    var relZ = (double)(p.Z - _jumpLip.Z);
                    var alongP = relX * jfxS + relZ * jfzS;

                    if (alongP >= 0)
                        continue;
                    var latP = relX * jfzS - relZ * jfxS;

                    if (Math.Abs(latP) < 50)
                        continue;
                    var cand = (_jumpLip.X + (fix64)(jfxS * alongP), p.Y, _jumpLip.Z + (fix64)(jfzS * alongP));
                    if (SegmentClear(_route[i - 1], cand, car) && SegmentClear(cand, _route[i + 1], car))
                        _route[i] = cand;
                }
            }
        }

        if (!_planToLip
            && (_goalKind == GoalKind.Gate || _goalKind == GoalKind.Hoop)
            && _route.Count > 0)
        {
            var lastPt = _route[^1];
            _route[^1] = (_goalX, lastPt.Y, _goalZ);
        }

        _routeCost = FindNode(found.Value).Cost;
        _hasRoute = true;
        _progressSeg = 0;
        _unreachable = false;
        _routeRevision = Nav.Revision;
        _status = _jumpActive ? NavigationStatus.ApproachingJump : NavigationStatus.Driving;
        _sFinished = true;

        return true;
    }

    // Progress can reach the last segment before the car has rounded the bend it starts at, with a wall in between.
    private bool BendStillAhead(BackendCar car, (fix64 X, fix64 Y, fix64 Z) next)
    {
        if (_goalKind != GoalKind.Gate || _jumpActive || _progressSeg <= 0 || _progressSeg != _route.Count - 2)
            return false;
        var y = ApproxPosSpaceY(car);
        var bend = _route[_progressSeg];

        // A moving car already past the bend loses more by turning back for it.
        if (fix64.Abs(car.CarPhysics.Speed) > 60
            && Math.Abs(AngleDiff(CourseDeg(car), AimDegTo(car, bend.X, bend.Z))) > 90)
            return false;

        return fix64.Abs(bend.Y - y) <= 300
               && DistXZ(car.Position.X, car.Position.Z, bend.X, bend.Z) is > 150 and < 3000
               && BarrierBetween(car.Position.X, car.Position.Z, next.X, next.Z, y)
               && !BarrierBetween(car.Position.X, car.Position.Z, bend.X, bend.Z, y);
    }

    private bool TryAirStep(
        NodeKey cur,
        fix64 curY,
        BackendCar car,
        PriorityQueue<NodeKey, double> open,
        ref NodeKey? found
    )
    {
        EnsureLipMap();
        var cellKey = ((long)cur.Cx << 32) | (uint)cur.Cz;

        if (!_lipByCell.TryGetValue(cellKey, out var cand))
            return false;
        var landCx = StageNavigation.CellOf(cand.Point.X);
        var landCz = StageNavigation.CellOf(cand.Point.Z);
        var landKey = new NodeKey(landCx, landCz, (int)(cand.Point.Y / 50));
        var ok = false;
        foreach (var s in Nav.GetSupports(landCx, landCz))
            if (!s.Blocked && s.OwnerIndex == cand.LandingOwnerIndex && fix64.Abs(s.Y - cand.Point.Y) <= 600)
                ok = true;

        if (!ok)
            return false;
        var dist = DistXZ(cand.Lip.X, cand.Lip.Z, cand.Point.X, cand.Point.Z);
        var ng = FindNode(cur).Cost + dist + 500;
        ref var old = ref FindNode(landKey);

        if (!Unsafe.IsNullRef(ref old) && old.Cost <= ng)
            return true;
        SetNode(landKey, new NodeState { Cost = ng, Previous = cur, HasPrevious = true });
        open.Enqueue(landKey, ng + Heuristic(landCx, landCz, car));
        if (_sGoalTest is not null && _sGoalTest(landKey))
            found = landKey;

        return true;
    }

    private bool SegHitsAvoid((fix64 X, fix64 Y, fix64 Z) a, (fix64 X, fix64 Y, fix64 Z) b)
    {
        if (_tick >= _avoidUntil)
            return false;
        var vx = (double)(b.X - a.X);
        var vz = (double)(b.Z - a.Z);
        var len2 = vx * vx + vz * vz;
        var tt3 = len2 > 0 ? Math.Clamp(
            (((double)_avoidX - (double)a.X) * vx + ((double)_avoidZ - (double)a.Z) * vz) / len2,
            0,
            1
        ) : 0;
        var cxp = (double)a.X + vx * tt3;
        var czp = (double)a.Z + vz * tt3;
        var dx3 = cxp - (double)_avoidX;
        var dz3 = czp - (double)_avoidZ;

        return _avoidRadius * _avoidRadius >= dx3 * dx3 + dz3 * dz3 && dx3 * _avoidDirX + dz3 * _avoidDirZ > 0;
    }

    private List<(fix64 X, fix64 Y, fix64 Z)> SmoothRoute(List<NodeKey> path, BackendCar car)
    {
        _smoothBudget = 30000;
        var pts = new List<(fix64 X, fix64 Y, fix64 Z)>();
        foreach (var n in path)
            pts.Add((StageNavigation.CellCenter(n.Cx), n.Yq * 50, StageNavigation.CellCenter(n.Cz)));

        if (pts.Count <= 2)
            return pts;
        var result = new List<(fix64 X, fix64 Y, fix64 Z)> { pts[0] };
        var clearance = Math.Clamp(car.MaxRadius * 0.3, 120, 260);
        var i = 0;

        bool OwnedNear((fix64 X, fix64 Y, fix64 Z) p)
        {
            var sups = Nav.TryGetCachedSupports(StageNavigation.CellOf(p.X), StageNavigation.CellOf(p.Z));

            if (sups is null)
                return false;

            foreach (var s in sups)
                if (!s.Blocked && s.OwnerIndex >= 0 && fix64.Abs(s.Y - p.Y) <= 600)
                    return true;

            return false;
        }

        while (i < pts.Count - 1)
        {
            var lo = i + 1;
            var hi = pts.Count - 1;
            var best = i + 1;

            for (var k = i + 1; k < pts.Count; k++)
            {
                if (DistXZ(pts[k - 1].X, pts[k - 1].Z, pts[k].X, pts[k].Z) > 2500)
                {
                    hi = k - 1;

                    break;
                }
            }

            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;

                var needOwned = OwnedNear(pts[i]) && OwnedNear(pts[mid]);

                if (SegmentClear(pts[i], pts[mid], car, requireOwned: needOwned, clearance: clearance)
                    && !SegHitsAvoid(pts[i], pts[mid])
                    && !SegHitsHazard(pts[i], pts[mid]))
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                    hi = mid - 1;
            }

            result.Add(pts[best]);
            i = best;
        }

        for (var pass = 0; pass < 4 && result.Count >= 3; pass++)
        {
            for (var k = 1; k < result.Count - 1; k++)
            {
                var a = result[k - 1];
                var b = result[k];
                var c = result[k + 1];
                var dirX = (double)(c.X - a.X);
                var dirZ = (double)(c.Z - a.Z);
                var len = Math.Sqrt(dirX * dirX + dirZ * dirZ);

                if (len < 1e-6)
                    continue;
                var perpX = dirZ / len;
                var perpZ = -dirX / len;
                var curCost = HeadingChangeCost(a, b, c);

                foreach (var off in new[] { -200.0, 200.0 })
                {
                    var cand = (b.X + (fix64)(perpX * off), b.Y, b.Z + (fix64)(perpZ * off));
                    var needOwned = OwnedNear(a) && OwnedNear(c);

                    if (!SegmentClear(a, cand, car, requireOwned: needOwned, clearance: clearance)
                        || !SegmentClear(cand, c, car, requireOwned: needOwned, clearance: clearance)
                        || SegHitsHazard(a, cand)
                        || SegHitsHazard(cand, c))
                        continue;
                    var candCost = HeadingChangeCost(a, cand, c);

                    if (candCost < curCost)
                    {
                        result[k] = cand;
                        curCost = candCost;
                    }
                }
            }
        }

        return result;
    }

    private static double HeadingChangeCost(
        (fix64 X, fix64 Y, fix64 Z) a,
        (fix64 X, fix64 Y, fix64 Z) b,
        (fix64 X, fix64 Y, fix64 Z) c
    )
    {
        var d1X = (double)(b.X - a.X);
        var d1Z = (double)(b.Z - a.Z);
        var d2X = (double)(c.X - b.X);
        var d2Z = (double)(c.Z - b.Z);
        var l1 = Math.Sqrt(d1X * d1X + d1Z * d1Z);
        var l2 = Math.Sqrt(d2X * d2X + d2Z * d2Z);

        if (l1 < 1e-6 || l2 < 1e-6)
            return 0;
        var ux = d1X / l1 - d2X / l2;
        var uz = d1Z / l1 - d2Z / l2;

        return ux * ux + uz * uz;
    }

    private bool SegmentClear(
        (fix64 X, fix64 Y, fix64 Z) a,
        (fix64 X, fix64 Y, fix64 Z) b,
        BackendCar car,
        bool probeUncached = false,
        bool requireOwned = false,
        double clearance = 0,
        bool avoidBumps = false
    )
    {
        var dx = (double)(b.X - a.X);
        var dz = (double)(b.Z - a.Z);
        var dy = (double)(b.Y - a.Y);
        var len = Math.Sqrt(dx * dx + dz * dz);
        var steps = Math.Max(1, (int)(len / 100));
        var sideX = len > 1e-6 ? -dz / len : 0;
        var sideZ = len > 1e-6 ? dx / len : 0;
        var (lastX, level, lastZ) = a;

        for (var s = 1; s < steps; s++)
        {
            if (--_smoothBudget < 0)
                return false;
            var t = (double)s / steps;
            var x = a.X + (fix64)(dx * t);
            var z = a.Z + (fix64)(dz * t);
            var y = a.Y + (fix64)(dy * t);
            var supports = Nav.TryGetCachedSupports(StageNavigation.CellOf(x), StageNavigation.CellOf(z));

            if (supports is null)
            {
                if (!probeUncached)
                    return false;
                supports = Nav.ProbeSupportsAt(x, z);
            }

            var ok = false;
            var nearest = level;

            foreach (var sup in supports)
            {
                if (sup.Blocked || (avoidBumps && sup.Bumpy))
                    continue;

                if (fix64.Abs(sup.Y - y) <= 600
                    && (!requireOwned || sup.OwnerIndex >= 0)
                    && (!ok || fix64.Abs(sup.Y - level) < fix64.Abs(nearest - level)))
                {
                    ok = true;
                    nearest = sup.Y;
                }
            }

            if (!ok || Nav.ClimbsFace(lastX, lastZ, level, x, z, nearest))
                return false;
            (lastX, level, lastZ) = (x, nearest, z);

            if (clearance > 0.5 && len > 1e-6)
            {
                for (var side = -1; side <= 1; side += 2)
                {
                    var sx = x + (fix64)(sideX * clearance * side);
                    var sz = z + (fix64)(sideZ * clearance * side);
                    var ss = Nav.TryGetCachedSupports(StageNavigation.CellOf(sx), StageNavigation.CellOf(sz));

                    if (ss is null)
                    {
                        if (!probeUncached)
                            return false;
                        ss = Nav.ProbeSupportsAt(sx, sz);
                    }

                    var sideOk = false;

                    foreach (var sup in ss)
                    {
                        if (!sup.Blocked && fix64.Abs(sup.Y - y) <= 300 && (!requireOwned || sup.OwnerIndex >= 0))
                        {
                            sideOk = true;

                            break;
                        }
                    }

                    if (!sideOk)
                        return false;
                }
            }
        }

        return true;
    }

    private bool SegHitsHazard((fix64 X, fix64 Y, fix64 Z) a, (fix64 X, fix64 Y, fix64 Z) b)
    {
        var dx = (double)(b.X - a.X);
        var dz = (double)(b.Z - a.Z);
        var dy = (double)(b.Y - a.Y);
        var len = Math.Sqrt(dx * dx + dz * dz);
        var steps = Math.Max(1, (int)(len / 200));

        for (var s = 1; s < steps; s++)
        {
            var t = (double)s / steps;
            var x = a.X + (fix64)(dx * t);
            var z = a.Z + (fix64)(dz * t);
            var y = a.Y + (fix64)(dy * t);
            var supports = Nav.TryGetCachedSupports(StageNavigation.CellOf(x), StageNavigation.CellOf(z));

            if (supports is null)
                continue;

            foreach (var sup in supports)
                if (!sup.Blocked && (sup.Bumpy || sup.HazardPerSec > 0) && fix64.Abs(sup.Y - y) <= 600)
                    return true;
        }

        return false;
    }

    private bool ClearRunoff(fix64 x, fix64 z, fix64 endX, fix64 endZ, fix64 y, double width)
    {
        if (fix64.Abs(y - World.Ground) > 100)
            return false;
        var dx = (double)(endX - x);
        var dz = (double)(endZ - z);
        var length = Math.Sqrt(dx * dx + dz * dz);

        if (length < 1 || length > 10000)
            return false;

        var steps = (int)Math.Ceiling(length / 100);

        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;

            for (var side = -1; side <= 1; side++)
            {
                var sx = x + (fix64)(dx * t - side * width * dz / length);
                var sz = z + (fix64)(dz * t + side * width * dx / length);

                if (Nav.HasWallBounds && (sx < Nav.WallMinX || sx > Nav.WallMaxX || sz < Nav.WallMinZ || sz > Nav.WallMaxZ))
                    return false;
                var clear = false;

                foreach (var support in Nav.GetSupports(StageNavigation.CellOf(sx), StageNavigation.CellOf(sz)))
                {
                    if (support.Blocked || support.Bumpy || support.HazardPerSec > 0 || fix64.Abs(support.Y - y) > 100)
                        continue;
                    clear = true;

                    break;
                }

                if (!clear)
                    return false;
            }
        }

        return true;
    }

    private readonly Dictionary<(fix64 X, fix64 Z, fix64 Dx, fix64 Dz, fix64 Y), bool> _openCorners = new();
    private long _cornerRevision = -1;

    private bool HasRunoff(fix64 x, fix64 y, fix64 z, double dx, double dz, double length, BackendCar car)
    {
        if (_cornerRevision != Nav.Revision)
        {
            _openCorners.Clear();
            _cornerRevision = Nav.Revision;
        }

        var key = (x, z, Dx: (fix64)(dx * 2500 / length), Dz: (fix64)(dz * 2500 / length), y);

        if (!_openCorners.TryGetValue(key, out var clear))
        {
            clear = ClearRunoff(x, z, x + key.Dx, z + key.Dz, y, car.MaxRadius);
            if (_openCorners.Count >= 512)
                _openCorners.Clear();
            _openCorners[key] = clear;
        }

        return clear;
    }

    // The measured lateral grip includes the wheel's wind-up, which the arc accounts for separately.
    private const double ArcGrip = 1.5;
    private const double ArcStart = 1.3;
    private const double ArcRange = 9000;

    // The circle from the car's course into the gate. Starts the turn once that circle nears the tightest one the
    // car can hold at this speed, leaves the centre of the opening only as far as it must, and returns the speed
    // at which the circle still fits.
    private double ArcIntoGate(BackendCar car, NavProfile profile, ref fix64 tx, ref fix64 tz)
    {
        var speed = Math.Abs((double)car.CarPhysics.Speed);
        var distance = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ);

        if (speed < 60
            || distance > ArcRange
            || fix64.Abs(_goalY - World.Ground) > 100
            || fix64.Abs(ApproxPosSpaceY(car) - World.Ground) > 100)
            return double.MaxValue;

        for (var i = _progressSeg; i < _route.Count; i++)
            if (fix64.Abs(_route[i].Y - World.Ground) > 100)
                return double.MaxValue;
        var velocity = speed * Math.Max(profile.DispPerStat, 0.001);
        var course = (CourseDeg(car) + 90) * Math.PI / 180;
        double cx = Math.Cos(course), cz = Math.Sin(course);
        // The wheel takes a few ticks to reach full lock; the arc starts where it gets there.
        var lag = velocity * car.Stats.TurnRadius
                  / (2 * Math.Max((double)car.Stats.Turn * (double)Physics.PHYSICS_MULTIPLIER_F64, 0.1));
        var px = (double)car.Position.X + cx * lag;
        var pz = (double)car.Position.Z + cz * lag;

        var gate = _stage.Checkpoints[_goalIndex];
        var bounds = gate.OriginalPlacement.CustomTriggerBounds ?? StageTriggerBounds.CheckpointDefault;
        var yaw = (double)gate.Rotation.Xz.Degrees * Math.PI / 180;
        var reach = Math.Max(0, bounds.Width * 0.5 - car.MaxRadius);
        var grip = Math.Max(profile.LatAccelDisp, 0.05) * ArcGrip;
        var tightest = velocity * velocity / grip;
        double radius = 0, aimX = 0, aimZ = 0;
        // Past a wall end the gate is off to the side, and any opening that is in reach has to do.
        var hairpin = distance < 2500
                      && _progressSeg >= _route.Count - 2
                      && cx * (double)(_goalX - car.Position.X) + cz * (double)(_goalZ - car.Position.Z) < distance * 0.5;

        for (var i = 0; i < 7 && radius < tightest; i++)
        {
            var offset = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1) * reach / 3;
            var gx = (double)_goalX + Math.Cos(yaw) * offset;
            var gz = (double)_goalZ + Math.Sin(yaw) * offset;
            double dx = gx - px, dz = gz - pz;
            // d / (2 sin) = d^2 / (2 |cross|) for a unit course vector.
            var r = (dx * dx + dz * dz) / Math.Max(2 * Math.Abs(cx * dz - cz * dx), 1);

            if (r <= radius
                || hairpin
                && !ClearRunoff(car.Position.X, car.Position.Z, (fix64)gx, (fix64)gz, World.Ground, car.MaxRadius))
                continue;
            radius = r;
            aimX = gx;
            aimZ = gz;
        }

        if (radius <= 0
            || radius > ArcStart * tightest)
            return double.MaxValue;
        var gateNx = -Math.Sin(yaw);
        var gateNz = Math.Cos(yaw);
        var carRelX = (double)car.Position.X - (double)_goalX;
        var carRelZ = (double)car.Position.Z - (double)_goalZ;
        var toward = carRelX * gateNx + carRelZ * gateNz;
        var approachDot = toward >= 0 ? -(cx * gateNx + cz * gateNz) : cx * gateNx + cz * gateNz;

        if (!hairpin
            && !ClearRunoff(car.Position.X, car.Position.Z, (fix64)aimX, (fix64)aimZ, World.Ground, car.MaxRadius))
            return double.MaxValue;

        if (approachDot > 0.92
            && car.CarPhysics.Power >= (fix64)75
            && (double)car.Stats.Swits[2] >= 295
            && ClearRunoff(car.Position.X, car.Position.Z, _goalX, _goalZ, World.Ground, car.MaxRadius)
            && SegmentClear(
                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                (_goalX, _goalY, _goalZ),
                car
            ))
        {
            double cdx = (double)_goalX - px, cdz = (double)_goalZ - pz;
            var centerRadius = (cdx * cdx + cdz * cdz) / Math.Max(2 * Math.Abs(cx * cdz - cz * cdx), 1);

            if (centerRadius > 0)
            {
                tx = _goalX;
                tz = _goalZ;

                return centerRadius <= ArcStart * tightest
                    ? Math.Sqrt(grip * centerRadius) / Math.Max(profile.DispPerStat, 0.001)
                    : double.MaxValue;
            }
        }

        tx = (fix64)aimX;
        tz = (fix64)aimZ;

        return Math.Sqrt(grip * radius) / Math.Max(profile.DispPerStat, 0.001);
    }

    private const double ExitLength = 6000;
    private readonly Dictionary<int, (double X, double Z, double Left, double Right)?> _exits = [];
    private long _exitRevision = -1;

    // Direction of the road leaving a gate, and the room to a barrier on either side of its first stretch.
    private (double X, double Z, double Left, double Right)? ExitOf(int gate)
    {
        if (_exitRevision != Nav.Revision)
        {
            _exits.Clear();
            _exitRevision = Nav.Revision;
        }

        if (Nav.GateRoutes is not { Length: > 1 } routes)
            return null;
        if (!_exits.TryGetValue(gate, out var exit))
            _exits[gate] = exit = MeasureExit(routes[(gate + 1) % routes.Length]);

        return exit;
    }

    private (double X, double Z, double Left, double Right)? MeasureExit(List<(fix64 X, fix64 Y, fix64 Z)> route)
    {
        var points = new List<(double X, double Z)>();
        var walked = 0.0;

        for (var i = 1; i < route.Count && walked < ExitLength; i++)
        {
            if (fix64.Abs(route[i].Y - World.Ground) > 100)
                return null;
            var length = DistXZ(route[i - 1].X, route[i - 1].Z, route[i].X, route[i].Z);

            for (var s = 0.0; s < length && walked + s < ExitLength; s += 300)
                points.Add(((double)route[i - 1].X + (double)(route[i].X - route[i - 1].X) * s / length,
                    (double)route[i - 1].Z + (double)(route[i].Z - route[i - 1].Z) * s / length));
            walked += length;
        }

        if (points.Count < 8)
            return null;
        var from = points[points.Count / 4];
        double dx = points[^1].X - from.X, dz = points[^1].Z - from.Z;
        var len = Math.Sqrt(dx * dx + dz * dz);

        if (len < 1000)
            return null;
        dx /= len;
        dz /= len;

        // Only a straight road has one direction to turn onto.
        for (var i = points.Count / 4; i < points.Count; i++)
            if (Math.Abs((points[i].X - from.X) * dz - (points[i].Z - from.Z) * dx) > 500)
                return null;

        // A ramp ahead needs the speed more than the turn needs the room.
        for (var ahead = 0.0; ahead < 10000; ahead += StageNavigation.CellSize)
            foreach (var support in Nav.ProbeSupportsAt((fix64)(points[0].X + dx * ahead), (fix64)(points[0].Z + dz * ahead)))
                if (World.Ground - support.Y > 200)
                    return null;

        return (dx, dz, Room(1), Room(-1));

        // Posts beside the road do not count, only a barrier along a good part of it.
        double Room(int sign)
        {
            var room = double.MaxValue;
            var walls = 0;

            foreach (var (x, z) in points)
            {
                for (var side = 200; side <= 1600; side += StageNavigation.CellSize)
                {
                    if (!Walled(x - dz * side * sign, z + dx * side * sign))
                        continue;
                    room = Math.Min(room, side);
                    walls++;

                    break;
                }
            }

            return walls * 4 >= points.Count ? room : double.MaxValue;
        }

        // Probes directly: the searches depend on which cells are cached, so measuring must not add any.
        bool Walled(double x, double z)
        {
            var walled = false;

            foreach (var support in Nav.ProbeSupportsAt((fix64)x, (fix64)z))
            {
                if (fix64.Abs(support.Y - World.Ground) > 300)
                    continue;

                if (!support.Blocked)
                    return false;
                walled = true;
            }

            return walled;
        }
    }

    // The speed at which the turn left over after a gate still fits before the barrier on its outside.
    private double ExitSpeed(BackendCar car, NavProfile profile, int gate, bool crossed)
    {
        var position = _stage.Checkpoints[gate].Position;
        double toX = (double)(position.X - car.Position.X), toZ = (double)(position.Z - car.Position.Z);
        var distance = Math.Sqrt(toX * toX + toZ * toZ);

        if (distance > ExitLength
            || distance < 1
            || fix64.Abs(position.Y - World.Ground) > 100
            || fix64.Abs(ApproxPosSpaceY(car) - World.Ground) > 100
            || ExitOf(gate) is not { } exit)
            return double.MaxValue;
        double ax = toX / distance, az = toZ / distance;

        if (crossed)
        {
            var course = (CourseDeg(car) + 90) * Math.PI / 180;
            ax = Math.Cos(course);
            az = Math.Sin(course);
        }

        var across = exit.X * az - exit.Z * ax;
        var room = across > 0 ? exit.Left : exit.Right;

        // Closer than a car's width, the route is hugging something rather than running down a walled road.
        if (room > 1600 || room < 2 * (double)car.MaxRadius)
            return double.MaxValue;
        if (crossed)
            room -= (exit.X * -toZ - exit.Z * -toX) * Math.Sign(across);
        room = Math.Max(room - car.MaxRadius, 100);
        var along = Math.Clamp(ax * exit.X + az * exit.Z, -1, 1);
        var disp = Math.Max(profile.DispPerStat, 0.001);
        var grip = Math.Max(profile.LatAccelDisp, 0.05) * ArcGrip;
        // Sideways travel is v * lag * sin + v^2 / grip * (1 - cos); solve for v.
        var linear = Math.Abs(across) * car.Stats.TurnRadius
                     / (2 * Math.Max((double)car.Stats.Turn * (double)Physics.PHYSICS_MULTIPLIER_F64, 0.1));
        var square = Math.Max((1 - along) / grip, 1e-9);
        var fits = (Math.Sqrt(linear * linear + 4 * square * room) - linear) / (2 * square) / disp;

        return crossed
            ? fits
            : Math.Sqrt(fits * fits + 2 * Math.Max(profile.BrakeDecelStatPerTick, 0.001) / disp * distance);
    }

    private void AimThroughGate(BackendCar car, double look, ref fix64 tx, ref fix64 tz)
    {
        if (Nav.GateRoutes is not { Length: > 1 } routes
            || _stage.Checkpoints[_goalIndex].OriginalPlacement.CustomTriggerBounds
            != null)
            return;
        var x = car.Position.X;
        var z = car.Position.Z;
        var distance = DistXZ(x, z, _goalX, _goalZ);

        if (distance < 300 || distance > Math.Min(look, 1800) || fix64.Abs(ApproxPosSpaceY(car) - World.Ground) > 100)
            return;

        var next = (_goalIndex + 1) % routes.Length;
        var destination = _stage.Checkpoints[next].Position;
        // A switchback's first bend doesn't describe the direction out of the turn.
        var nextX = (double)(destination.X - _goalX);
        var nextZ = (double)(destination.Z - _goalZ);
        var dot = nextX * (double)(_goalX - x) + nextZ * (double)(_goalZ - z);

        if (dot < -0.8 * distance * Math.Sqrt(nextX * nextX + nextZ * nextZ))
            return;
        var exit = routes[next];

        foreach (var point in exit)
        {
            if (fix64.Abs(point.Y - World.Ground) > 100)
                return;
            var length = DistXZ(_goalX, _goalZ, point.X, point.Z);

            if (length < 2000)
                continue;
            var dx = (double)(point.X - _goalX) / length;
            var dz = (double)(point.Z - _goalZ) / length;
            var forward = dx * (double)(_goalX - x) + dz * (double)(_goalZ - z);

            if (forward < 0 || forward > distance * 0.7)
                return;

            // Lead the turn inside the opening, not all the way to the next road.
            var lead = Math.Min(400, look - distance);
            var ax = _goalX + (fix64)(dx * lead);
            var az = _goalZ + (fix64)(dz * lead);

            if (HasRunoff(_goalX, _goalY, _goalZ, dx, dz, 1, car)
                && ClearRunoff(
                    _goalX,
                    _goalZ,
                    _goalX + (fix64)((double)(_goalX - x) * 2500 / distance),
                    _goalZ + (fix64)((double)(_goalZ - z) * 2500 / distance),
                    _goalY,
                    car.MaxRadius
                )
                && ClearRunoff(x, z, ax, az, World.Ground, car.MaxRadius))
            {
                tx = ax;
                tz = az;
            }

            return;
        }
    }

    private NavigationDecision FollowRoute(IReadOnlyList<ClientSidePlayer> players, BackendCar car, NavigationIntent intent)
    {
        if (_route.Count == 0)
            return BrakeDecision(car, intent);
        var mad = car.CarPhysics;
        var speed = (double)mad.Speed;
        var absSpeed = Math.Abs(speed);

        while (_progressSeg < _route.Count - 2)
        {
            var a = _route[_progressSeg];
            var b = _route[_progressSeg + 1];
            var vx = (double)(b.X - a.X);
            var vz = (double)(b.Z - a.Z);
            var wx = (double)(car.Position.X - a.X);
            var wz = (double)(car.Position.Z - a.Z);
            var len2 = vx * vx + vz * vz;
            var t = len2 <= 0 ? 1 : (wx * vx + wz * vz) / len2;

            if (t >= 1 || DistXZ(car.Position.X, car.Position.Z, b.X, b.Z) < 1200)
                _progressSeg++;
            else
                break;
        }

        var baseWide = _goalKind == GoalKind.Gate
                       && !_gateMissed
                       && !_jumpActive
                       && !intent.Wasting
                       && fix64.Abs(_goalY - World.Ground) <= 100;
        var canRunWide = baseWide
                         && intent.Road != NavigationRoadStyle.Follow
                         && (mad.Power >= 75
                             || intent.Road == NavigationRoadStyle.Cut
                             || LapHasAircheck && car.Stats.Airs < (fix64)0.5
                             || car.Stats.Grip < (fix64)19
                             || !LapHasAircheck
                             && car.Stats.Grip <= (fix64)20
                             && Math.Abs((double)car.Stats.Swits[2]) <= 285);
        var wideCorner = canRunWide;
        var wideLook = canRunWide || baseWide && LapHasAircheck && car.Stats.Grip <= (fix64)22;
        var look = Math.Clamp(absSpeed * 10, 400, 3500);

        if (wideLook && car.TotalCheckpoint > 0 && _goalIndex >= 0 && _goalIndex < _stage.Checkpoints.Count)
        {
            var previous = _stage.Checkpoints[(_goalIndex + _stage.Checkpoints.Count - 1) % _stage.Checkpoints.Count].Position;
            if (DistXZ(car.Position.X, car.Position.Z, previous.X, previous.Z) < 9000)
                look = Math.Clamp(absSpeed * 18, 400, 5500);
        }

        var tx = _route[^1].X;
        var tz = _route[^1].Z;

        if (_route.Count >= 2)
        {
            var seg = _route.Count >= 2 ? Math.Min(_progressSeg, _route.Count - 2) : 0;
            var a0 = _route[seg];
            var b0 = _route[seg + 1];
            var vx0 = (double)(b0.X - a0.X);
            var vz0 = (double)(b0.Z - a0.Z);
            var wx0 = (double)(car.Position.X - a0.X);
            var wz0 = (double)(car.Position.Z - a0.Z);
            var len20 = vx0 * vx0 + vz0 * vz0;
            var t0 = len20 <= 0 ? 0 : Math.Clamp((wx0 * vx0 + wz0 * vz0) / len20, 0, 1);
            var remaining0 = look;
            var curX = a0.X + (fix64)(vx0 * t0);
            var curZ = a0.Z + (fix64)(vz0 * t0);

            for (var i = seg; i < _route.Count - 1; i++)
            {
                var a = i == seg ? (X: curX, Y: _route[i].Y, Z: curZ) : _route[i];
                var b = _route[i + 1];
                var segLen = DistXZ(a.X, a.Z, b.X, b.Z);

                if (segLen >= remaining0)
                {
                    var tt = segLen <= 0 ? 0 : remaining0 / segLen;
                    tx = a.X + (fix64)(((double)(b.X - a.X)) * tt);
                    tz = a.Z + (fix64)(((double)(b.Z - a.Z)) * tt);

                    break;
                }

                remaining0 -= segLen;
                tx = b.X;
                tz = b.Z;
            }
        }

        if (_progressSeg >= _route.Count - 2)
        {
            tx = _route[^1].X;
            tz = _route[^1].Z;
        }

        if (_route.Count <= 2
            && (_goalKind == GoalKind.Gate || _goalKind == GoalKind.Hoop)
            && DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) < 3000
            && SegmentClear(
                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                (_goalX, ApproxPosSpaceY(car), _goalZ),
                car
            ))
        {
            tx = _goalX;
            tz = _goalZ;
        }

        if (canRunWide && _progressSeg >= _route.Count - 2)
            AimThroughGate(car, look, ref tx, ref tz);

        var laneMisaligned = false;
        var laneTargeted = false;
        {
            fix64 lineX = _goalX;
            fix64 lineZ = _goalZ;
            double fxL = 0.0;
            double fzL = 1.0;
            var laneActive = false;
            var laneLatTol = 100.0;
            var laneIsJump = false;

            if (_planToLip && _jumpActive)
            {
                laneActive = true;
                laneLatTol = 300;
                laneIsJump = true;
                lineX = _jumpLip.X;
                lineZ = _jumpLip.Z;
                var jdxL = (double)(_jumpLanding.X - _jumpLip.X);
                var jdzL = (double)(_jumpLanding.Z - _jumpLip.Z);
                var jlL = Math.Sqrt(jdxL * jdxL + jdzL * jdzL);

                if (jlL > 1)
                {
                    fxL = jdxL / jlL;
                    fzL = jdzL / jlL;
                }
            }
            else if (_goalKind == GoalKind.Gate
                     && _stage.Checkpoints.Count > 0
                     && Math.Abs((double)_goalY - World.Ground)
                     > 1200)
            {
                laneActive = true;
                laneLatTol = 300;
                var gyawL = (double)_stage.Checkpoints[_goalIndex].Rotation.Xz.Degrees * Math.PI / 180;
                fxL = -Math.Sin(gyawL);
                fzL = Math.Cos(gyawL);

                // A gate's yaw does not say which way it is crossed. Facing the lane the wrong way, cars leaving
                // Evil Clown's gate 6 steered for a lane pointing away from gate 7 and drove into the north wall.
                if (fxL * (double)(_goalX - car.Position.X) + fzL * (double)(_goalZ - car.Position.Z) < 0)
                {
                    fxL = -fxL;
                    fzL = -fzL;
                }
            }

            var onJumpRamp = laneIsJump
                             && Nav.TryGetSupportNear(
                                 car.Position.X,
                                 car.Position.Z,
                                 ApproxPosSpaceY(car),
                                 out var lsNow2
                             )
                             && lsNow2.OwnerIndex == _jumpCandidate.OwnerIndex;

            if (laneActive && !_entryActive)
            {
                var relXl = (double)(car.Position.X - lineX);
                var relZl = (double)(car.Position.Z - lineZ);
                var latL = relXl * fzL - relZl * fxL;
                var alongL = relXl * fxL + relZl * fzL;
                var aimL = Math.Atan2(fzL, fxL) * 180 / Math.PI - 90;
                var hdgL = Math.Abs(AngleDiff(HeadingDeg(car), aimL));
                laneMisaligned = Math.Abs(latL) > laneLatTol || hdgL > 35;

                if (laneMisaligned && !onJumpRamp)
                {
                    var dampX = fxL - fzL * (latL / 12000);
                    var dampZ = fzL + fxL * (latL / 12000);
                    tx = car.Position.X + (fix64)(dampX * 2000);
                    tz = car.Position.Z + (fix64)(dampZ * 2000);
                    laneTargeted = true;
                }
                else if (_goalKind == GoalKind.Gate)
                {
                    if (laneIsJump && !onJumpRamp)
                    {
                        var dampX2 = fxL - fzL * (latL / 12000);
                        var dampZ2 = fzL + fxL * (latL / 12000);
                        tx = car.Position.X + (fix64)(dampX2 * 2000);
                        tz = car.Position.Z + (fix64)(dampZ2 * 2000);
                    }
                    else
                    {
                        tx = lineX + (fix64)(fxL * 2000);
                        tz = lineZ + (fix64)(fzL * 2000);
                    }

                    laneTargeted = true;
                }
            }
        }

        if (_planToLip && _jumpActive)
        {
            var jdxF = (double)(_jumpLanding.X - _jumpLip.X);
            var jdzF = (double)(_jumpLanding.Z - _jumpLip.Z);
            var jlF = Math.Sqrt(jdxF * jdxF + jdzF * jdzF);
            var alignedF = true;

            if (jlF > 1)
            {
                var fxF = jdxF / jlF;
                var fzF = jdzF / jlF;
                var latF = Math.Abs(
                    ((double)(car.Position.X - _jumpLip.X)) * fzF
                    - ((double)(car.Position.Z - _jumpLip.Z))
                    * fxF
                );
                var aimF = Math.Atan2(fzF, fxF) * 180 / Math.PI - 90;
                alignedF = latF < 400 && Math.Abs(AngleDiff(HeadingDeg(car), aimF)) < 20;
            }

            if (alignedF)
            {
                tx = _jumpLip.X;
                tz = _jumpLip.Z;
                laneTargeted = true;
            }
        }

        _smoothBudget = 2000;
        var rounding = false;

        if (!laneTargeted
            && !SegmentClear(
                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                (tx, ApproxPosSpaceY(car), tz),
                car,
                avoidBumps: true
            )
            && !(look > 3500 && ClearRunoff(car.Position.X, car.Position.Z, tx, tz, ApproxPosSpaceY(car), car.MaxRadius)))
        {
            var np = _route[Math.Min(_progressSeg + 1, _route.Count - 1)];
            rounding = BendStillAhead(car, np);
            if (rounding)
                np = _route[_progressSeg];
            tx = np.X;
            tz = np.Z;
        }

        var hoopCap = double.MaxValue;
        var takingRamp = !laneTargeted
                         && !_jumpActive
                         && !_recoverActive
                         && _goalKind == GoalKind.Gate
                         && !intent.Wasting
                         && (AimThroughHoopRamp(car, look, ref tx, ref tz, out hoopCap)
                             || !rounding && AimThroughRamp(car, look, ref tx, ref tz));

        // Small cuts sacrifice the exit heading for little distance saved.
        var directGate = false;

        if (canRunWide
            && !takingRamp
            && !rounding
            && !laneTargeted
            && _progressSeg < _route.Count - 2
            && absSpeed > 100
            && fix64.Abs(ApproxPosSpaceY(car) - World.Ground) <= 100)
        {
            var distance = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ);

            if (distance > look
                && distance < 6500
                && Math.Abs(AngleDiff(CourseDeg(car), AimDegTo(car, _goalX, _goalZ))) < 30)
            {
                var via = _route[_progressSeg + 1];
                var detour = DistXZ(car.Position.X, car.Position.Z, via.X, via.Z)
                             + DistXZ(via.X, via.Z, _goalX, _goalZ)
                             - distance;

                if (detour > 2 * car.MaxRadius
                    && detour > distance * 0.2
                    && ClearRunoff(car.Position.X, car.Position.Z, _goalX, _goalZ, _goalY, car.MaxRadius))
                {
                    tx = _goalX;
                    tz = _goalZ;
                    directGate = true;
                }
            }
        }

        // Sliding along the outside of a walled road, the route inside it looks close by and never gets nearer.
        if (_goalKind == GoalKind.Gate
            && !intent.Wasting
            && !_jumpActive
            && !laneTargeted
            && _tick - _hitTick < 1500
            && absSpeed < 90
            && _tick >= _wrongSideUntil
            && fix64.Abs(ApproxPosSpaceY(car) - World.Ground) <= 100
            && BarrierBetween(car.Position.X, car.Position.Z, tx, tz, World.Ground, probe: true))
        {
            if (++_wrongSideTicks > 120)
            {
                _wrongSideTicks = 0;
                _wrongSideUntil = _tick + 300;
                _hasRoute = false;
            }
        }
        else
            _wrongSideTicks = 0;

        var avoidCap = hoopCap;
        var hdgRadA = HeadingDeg(car) * Math.PI / 180;
        var fwdAx = -Math.Sin(hdgRadA);
        var fwdAz = Math.Cos(hdgRadA);
        var rightAx = fwdAz;
        var rightAz = -fwdAx;
        var speedA = Math.Max(absSpeed, 1.0);
        var profA = NavigationProbe.ProfileFor(car);
        var dispA = Math.Max(profA.DispPerStat, 0.001);
        var brakeA = Math.Max(profA.BrakeDecelStatPerTick, 0.001);
        var avoidLook = Math.Max(2600.0, speedA * dispA * 55.0);
        var avoidShift = 0.0;
        var avoidUrgent = false;

        if ((_goalKind == GoalKind.Gate || _goalKind == GoalKind.Hoop)
            && !rounding
            && DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) < 4000
            && !(Nav.TryGetSupportNear(car.Position.X, car.Position.Z, ApproxPosSpaceY(car), out var under)
                 && under.OwnerIndex < 0
                 && BarrierBetween(car.Position.X, car.Position.Z, _goalX, _goalZ, under.Y)))
        {
            tx = _goalX;
            tz = _goalZ;
        }

        if (!takingRamp && !laneTargeted && !_jumpActive && !intent.Wasting)
            AimBesideRamp(car, ref tx, ref tz);

        if (_goalKind == GoalKind.Gate && !_jumpActive && !_recoverActive && !intent.Wasting && !laneTargeted && absSpeed < 120)
        {
            AimRoundPost(car, ref tx, ref tz);
        }

        if (Overshot
            && _goalKind == GoalKind.Gate
            && !_jumpActive
            && ClearRunoff(car.Position.X, car.Position.Z, _goalX, _goalZ, World.Ground, car.MaxRadius))
        {
            tx = _goalX;
            tz = _goalZ;
        }

        if (_goalKind == GoalKind.Gate
            && !takingRamp
            && !rounding
            && !laneTargeted
            && !_jumpActive
            && !_recoverActive
            && !intent.Wasting)
        {
            var count = _stage.Checkpoints.Count;
            avoidCap = ArcIntoGate(car, profA, ref tx, ref tz);
            avoidCap = Math.Min(avoidCap, ExitSpeed(car, profA, _goalIndex, false));
            if (car.TotalCheckpoint > 0)
                avoidCap = Math.Min(avoidCap, ExitSpeed(car, profA, (_goalIndex + count - 1) % count, true));
            avoidCap = Math.Max(avoidCap, MaxSpeed(car) * 0.3);
        }

        var ourVx = fwdAx * speed * dispA;
        var ourVz = fwdAz * speed * dispA;

        for (var oi = 0; oi < players.Count; oi++)
        {
            var op = players[oi];

            if (ReferenceEquals(op, _player)
                || op.IsFake
                || op.Car is not { } oc
                || oc.Wasted
                || fix64.Abs(oc.Position.Y - car.Position.Y) > car.MaxRadius + oc.MaxRadius)
                continue;
            if (_goalKind == GoalKind.Intercept && oi == _goalIndex)
                continue;
            var odx = (double)(oc.Position.X - car.Position.X);
            var odz = (double)(oc.Position.Z - car.Position.Z);
            var aheadO = odx * fwdAx + odz * fwdAz;
            var clearO = Math.Max(520.0, (car.MaxRadius + oc.MaxRadius) * 1.15);

            if (aheadO < -clearO * 0.5 || aheadO > avoidLook + clearO)
                continue;
            var latO = odx * rightAx + odz * rightAz;

            if (Math.Abs(latO) >= clearO * 1.15)
                continue;

            var otherYaw = HeadingDeg(oc) * Math.PI / 180;
            var otherFwdX = -Math.Sin(otherYaw);
            var otherFwdZ = Math.Cos(otherYaw);
            var otherDisp = Math.Max(NavigationProbe.ProfileFor(oc).DispPerStat, 0.001);
            var otherSpeed = (double)oc.CarPhysics.Speed;
            var otherVx = otherFwdX * otherSpeed * otherDisp;
            var otherVz = otherFwdZ * otherSpeed * otherDisp;
            var rel2 = odx * odx + odz * odz;
            var rvx = otherVx - ourVx;
            var rvz = otherVz - ourVz;
            var rv2 = rvx * rvx + rvz * rvz;
            var tca = rv2 > 1e-6 ? -(odx * rvx + odz * rvz) / rv2 : double.MaxValue;
            var closest2 = tca > 0 && tca < 70 ? Math.Max(
                0,
                rel2
                - (odx * rvx + odz * rvz) * (odx * rvx + odz * rvz)
                / rv2
            ) : rel2;
            var collisionRisk = closest2 < clearO * clearO || rel2 < clearO * clearO * 0.8;

            if (!collisionRisk && (Math.Abs(latO) >= clearO || tca <= 0 || rv2 <= 1e-6))
                continue;

            var bothSlow = speedA < 60 && Math.Abs(otherSpeed) < 60;
            var levelSide = Math.Abs(aheadO) <= 150.0;
            var yieldCar = bothSlow
                ? aheadO > clearO
                : levelSide && _player.Index > op.Index;
            var sideO = Math.Abs(latO) > 35 ? -Math.Sign(latO) : ((_player.Index < op.Index) ? -1 : 1);
            var shiftO = sideO * (clearO * 1.2 - Math.Abs(latO));
            if (Math.Abs(shiftO) > Math.Abs(avoidShift))
                avoidShift = shiftO;
            if (collisionRisk && (tca >= 0 && tca < 45 || rel2 < clearO * clearO * 1.2))
                avoidUrgent = true;

            if (!collisionRisk && aheadO <= 0)
                continue;
            var otherAlong = otherSpeed * otherDisp * (otherFwdX * fwdAx + otherFwdZ * fwdAz) / dispA;
            if (otherAlong < 0)
                otherAlong = 0;
            // Reserve reaction distance for the closing speed, not our entire speed.
            var closing = Math.Max(0, speedA - otherAlong);
            var gap = aheadO - clearO - closing * dispA * Physics.OriginalTicksPerNewTick;
            var allowed = otherAlong + Math.Sqrt(2 * brakeA / dispA * Math.Max(0, gap));

            if (bothSlow)
            {
                if (yieldCar)
                    avoidCap = Math.Min(avoidCap, allowed);
            }
            else if (aheadO > 0 || collisionRisk && levelSide && _player.Index > op.Index)
                avoidCap = Math.Min(avoidCap, allowed);
        }

        var zones = _stage.StageLoader.DeathZones;

        if (zones is not null && zones.Count > 0)
        {
            foreach (var zone in zones)
            {
                if (zone.Damage <= 0 || zone.Radius <= 0)
                    continue;
                var zdx = zone.X - (double)car.Position.X;
                var zdz = zone.Z - (double)car.Position.Z;
                var aheadZ = zdx * fwdAx + zdz * fwdAz;

                if (aheadZ < -zone.Radius || aheadZ > avoidLook)
                    continue;
                var latZ = zdx * rightAx + zdz * rightAz;
                var clearZ = zone.Radius + car.MaxRadius;

                if (Math.Abs(latZ) >= clearZ)
                    continue;
                var sideZ = Math.Abs(latZ) > 50 ? -Math.Sign(latZ) : (latZ == 0 ? 1 : -Math.Sign(latZ));
                var shiftZ = sideZ * (clearZ * 1.25 - Math.Abs(latZ));
                if (Math.Abs(shiftZ) > Math.Abs(avoidShift))
                    avoidShift = shiftZ;
                if (aheadZ < clearZ * 0.55 && Math.Abs(latZ) < clearZ * 0.45)
                    avoidCap = Math.Min(avoidCap, 60.0);
            }
        }

        if (avoidUrgent && Math.Abs(avoidShift) > 1)
        {
            var maxShift = Math.Max(550.0, car.MaxRadius * 1.6);
            var capShift = Math.Clamp(avoidShift, -maxShift, maxShift);
            if (!SurfaceAt(car, car.Position.X + (fix64)(rightAx * capShift), car.Position.Z + (fix64)(rightAz * capShift)))
                capShift *= 0.5;
            if (!SurfaceAt(car, car.Position.X + (fix64)(rightAx * capShift), car.Position.Z + (fix64)(rightAz * capShift)))
                capShift = 0;
            var routeDx = (double)(tx - car.Position.X);
            var routeDz = (double)(tz - car.Position.Z);
            var routeLen = Math.Sqrt(routeDx * routeDx + routeDz * routeDz);
            var horizon = Math.Clamp(speedA * dispA * 28.0, 900.0, 2200.0);

            if (routeLen > 100)
            {
                routeDx /= routeLen;
                routeDz /= routeLen;
            }
            else
            {
                routeDx = fwdAx;
                routeDz = fwdAz;
            }

            tx = car.Position.X + (fix64)(routeDx * horizon + rightAx * capShift);
            tz = car.Position.Z + (fix64)(routeDz * horizon + rightAz * capShift);
        }
        else if (Math.Abs(avoidShift) > 1)
        {
            var maxShift = Math.Max(420.0, car.MaxRadius * 1.15);
            var capShift = Math.Clamp(avoidShift, -maxShift, maxShift);
            tx += (fix64)(rightAx * capShift);
            tz += (fix64)(rightAz * capShift);
        }

        if (absSpeed >= 30)
            _slowSince = _tick;
        if (_goalKind == GoalKind.Gate
            && !_jumpActive
            && !_recoverActive
            && !intent.Wasting
            && (_tick < _wallExitUntil || _tick - _slowSince >= 60))
            SteerPastWall(car, ref tx, ref tz);

        var off = AngleDiff(HeadingDeg(car), AimDegTo(car, tx, tz));
        AimOffset = off;
        HasAim = true;
        var deadL = _jumpActive && _jumpAirborne ? 1 : 2;
        var maxWheelR = Math.Max(1.0, (double)car.Stats.TurnRadius);
        var wantWheelR = Math.Abs(off) <= deadL ? 0.0 : Math.Clamp(off * 1.1, -maxWheelR, maxWheelR);
        var wheelR = (double)car.TurningWheelAngle.Xz.Degrees;
        var left = wantWheelR > 0.01 && wheelR <= wantWheelR;
        var right = wantWheelR < -0.01 && wheelR >= wantWheelR;
        // Each flick of the wheel on a ramp face scrubs speed; a takeoff loses two thirds of it by the lip.
        if (!intent.Wasting && !_recoverActive && (left || right) && LeavesOverLip(car))
            left = right = false;
        var top = MaxSpeed(car);
        var desired = top;
        var profR = NavigationProbe.ProfileFor(car);
        var brakeDecelR = Math.Max(profR.BrakeDecelStatPerTick, 0.001);
        var dispR = Math.Max(profR.DispPerStat, 0.001);
        var stopWindowR = Math.Clamp(profR.StopDistanceFromTop, 3000.0, 16000.0);
        var maxTurnAhead = 0.0;
        var startVertex = Math.Min(_progressSeg, _route.Count - 2) + 1;
        var distAhead = 0.0;

        for (var i = startVertex; !takingRamp && !directGate && i < _route.Count - 1; i++)
        {
            var a = _route[i - 1];
            var b = _route[i];
            var c = _route[i + 1];
            if (i == startVertex)
                distAhead = DistXZ(car.Position.X, car.Position.Z, b.X, b.Z);
            else
                distAhead += DistXZ(_route[i - 1].X, _route[i - 1].Z, b.X, b.Z);

            if (distAhead > stopWindowR)
                break;
            var h1 = Math.Atan2((double)(b.Z - a.Z), (double)(b.X - a.X));
            var h2 = Math.Atan2((double)(c.Z - b.Z), (double)(c.X - b.X));
            var turn = Math.Abs(Math.IEEERemainder(h2 - h1, 2 * Math.PI)) * 180 / Math.PI;
            if (turn > maxTurnAhead)
                maxTurnAhead = turn;

            if (_planToLip && _jumpActive)
                break;

            // A route to an elevated gate still brakes for its ground corners; only the climb is exempt.
            if (_goalKind == GoalKind.Gate
                && Math.Abs((double)_goalY - World.Ground) > 1200
                && fix64.Abs(b.Y - World.Ground) > 100)
                break;
            var cornerSpeed = top;

            if (turn > 4)
            {
                var abx = (double)(b.X - a.X);
                var abz = (double)(b.Z - a.Z);
                var bcx = (double)(c.X - b.X);
                var bcz = (double)(c.Z - b.Z);
                var acx = abx + bcx;
                var acz = abz + bcz;
                var l1 = Math.Sqrt(abx * abx + abz * abz);
                var l2 = Math.Sqrt(bcx * bcx + bcz * bcz);
                var l3 = Math.Sqrt(acx * acx + acz * acz);
                var cross = Math.Abs(abx * bcz - abz * bcx);

                if (cross > 1e-6 && l1 > 1e-6 && l2 > 1e-6)
                {
                    // A grid step inside the car's width is not a corner to brake for, unless obstacles are right beside it.
                    if (turn < 90
                        && cross <= StageNavigation.CellSize * l3
                        && _goalKind == GoalKind.Gate
                        && !_gateMissed
                        && fix64.Abs(_goalY - World.Ground) <= 100
                        && fix64.Abs(c.Y - b.Y) <= 100
                        && fix64.Abs(a.Y - b.Y) <= 100)
                    {
                        if (!Nav.BesideSlider(b))
                            continue;
                        cornerSpeed = top * 0.6;
                    }
                    else
                    {
                        var radius = l1 * l2 * l3 / (2 * cross);
                        var latLimit = Math.Max(profR.LatAccelDisp, 0.05);
                        var vCurve = Math.Sqrt(latLimit * radius) / dispR;
                        cornerSpeed = Math.Clamp(vCurve, top * 0.22, top);
                        if (turn >= 90)
                            cornerSpeed = Math.Min(cornerSpeed, top * 0.6);
                        if (cornerSpeed < desired
                            && turn <= 105
                            && wideCorner
                            && fix64.Abs(c.Y - b.Y) <= 100
                            && fix64.Abs(a.Y - b.Y) <= 100
                            && HasRunoff(b.X, b.Y, b.Z, abx, abz, l1, car))
                            cornerSpeed = top;
                    }
                }
            }

            if (cornerSpeed < desired)
            {
                var allowedNow = Math.Sqrt(cornerSpeed * cornerSpeed + 2 * brakeDecelR / dispR * distAhead);
                if (allowedNow < desired)
                    desired = allowedNow;
            }
        }

        if (avoidCap < desired)
            desired = Math.Max(0, avoidCap);
        if (Overshot && _goalKind == GoalKind.Gate && !_jumpActive)
            desired = Math.Min(desired, OvershotSpeed(car, profR));
        if (_goalKind == GoalKind.Gate
            && !intent.Wasting
            && UpriseGateCap(car) is var upCap
            && upCap < desired)
            desired = upCap;
        if (Math.Abs(off) > 150)
            desired = Math.Min(desired, top * 0.7);
        if (laneMisaligned
            && !_planToLip
            && !(_goalKind == GoalKind.Gate
                 && Math.Abs((double)_goalY - World.Ground)
                 > 1200))
            desired = Math.Min(desired, top * 0.5);
        var capStyle = speed > 60
                       && (double)car.Stats.Grip <= 23
                       && (Math.Abs((double)car.CarPhysics.Pxy) > 20
                           && Math.Abs((double)car.CarPhysics.Pzy) < 90
                           && off < -25
                           && off > -120
                           || off > 0
                           && off < 25
                           && Math.Abs((double)car.CarPhysics.Pzy) >= 90
                           && (double)car.Stats.Grip > 18
                           && (double)car.Stats.Grip < 20);

        if (_goalKind == GoalKind.Gate
            && capStyle
            && !intent.Wasting
            && fix64.Abs(_goalY - World.Ground) <= 100
            && (mad.Mtouch || mad.Wtouch)
            && DistXZ(tx, tz, _goalX, _goalZ) < 600
            && DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ) < 4000
            && _goalIndex >= 0
            && _goalIndex < _stage.Checkpoints.Count)
        {
            var gate = _stage.Checkpoints[_goalIndex];
            var bounds = gate.OriginalPlacement.CustomTriggerBounds ?? StageTriggerBounds.CheckpointDefault;
            var gyaw = (double)gate.Rotation.Xz.Degrees * Math.PI / 180;
            var gnx = -Math.Sin(gyaw);
            var gnz = Math.Cos(gyaw);
            var gtx = Math.Cos(gyaw);
            var gtz = Math.Sin(gyaw);
            var relX = (double)(car.Position.X - gate.Position.X);
            var relZ = (double)(car.Position.Z - gate.Position.Z);
            var plane = relX * gnx + relZ * gnz;
            var course = (CourseDeg(car) + 90) * Math.PI / 180;
            var cx = Math.Cos(course);
            var cz = Math.Sin(course);
            var approach = cx * gnx + cz * gnz;

            if (Math.Abs(approach) > 0.05 && plane * approach < 0)
            {
                var along = -plane / approach;

                if (along > 700 && along < 4500)
                {
                    var predLat = Math.Abs((relX + cx * along) * gtx + (relZ + cz * along) * gtz);

                    if (predLat > bounds.Width * 0.5 + 150)
                        desired = Math.Min(
                            desired,
                            top * Math.Clamp(1.0 - (Math.Abs(off) - 8) / 70.0, 0.45, 1.0)
                        );
                }
            }
        }

        if (_planToLip && _jumpActive && absSpeed > 0)
        {
            var dLipNow = DistXZ(car.Position.X, car.Position.Z, _jumpLip.X, _jumpLip.Z);
            var jdx = (double)(_jumpLanding.X - _jumpLip.X);
            var jdz = (double)(_jumpLanding.Z - _jumpLip.Z);
            var jl = Math.Sqrt(jdx * jdx + jdz * jdz);

            if (jl > 1)
            {
                var jdxn = jdx / jl;
                var jdzn = jdz / jl;
                var relX = (double)(car.Position.X - _jumpLip.X);
                var relZ = (double)(car.Position.Z - _jumpLip.Z);
                var alongLip = relX * jdxn + relZ * jdzn;
                var latLip = Math.Abs(relX * -jdzn + relZ * jdxn);
                var missed = false;

                if (dLipNow < 1200 && dLipNow > 300)
                {
                    var aimNow = Math.Atan2(jdzn, jdxn) * 180 / Math.PI - 90;
                    missed = Math.Abs(AngleDiff(HeadingDeg(car), aimNow)) > 20 || latLip > 700;
                }

                var onRampSupport = Nav.TryGetSupportNear(
                    car.Position.X,
                    car.Position.Z,
                    ApproxPosSpaceY(car),
                    out var lipSup
                )
                                    && lipSup.OwnerIndex == _jumpCandidate.OwnerIndex;
                var missedLip = !_jumpAirborne
                                && mad.Mtouch
                                && alongLip > Math.Max(250.0, car.MaxRadius * 1.5)
                                && !onRampSupport;

                if (missed || missedLip)
                {
                    _jumpActive = false;
                    _planToLip = false;
                    _hasRoute = false;
                    _jumpBoost = false;
                    _jumpCooldown = 378;
                }
            }
        }

        if (_leadCapActive)
        {
            var dCap = DistXZ(car.Position.X, car.Position.Z, _leadCapX, _leadCapZ);
            var profCap = NavigationProbe.ProfileFor(car);
            var decelCap = Math.Max(profCap.BrakeDecelStatPerTick, 0.001);
            var dispCap = Math.Max(profCap.DispPerStat, 0.001);
            var allowCap = Math.Sqrt(_leadCapSpeed * _leadCapSpeed + 2 * decelCap / dispCap * dCap);
            if (allowCap < desired)
                desired = allowCap;
        }

        if (_planToLip && _jumpActive)
        {
            desired = _jumpValidated ? JumpEntrySpeed : top;
        }

        _targetSpeedNow = desired;
        var up = desired >= top || speed < desired;
        var down = desired < top && speed > desired * 1.1 && speed > 2;
        var handb = Math.Abs(off) > 125 && absSpeed > top * 0.55 && desired < top * 0.45;

        if (_planToLip && _jumpActive)
        {
            handb = false;
            down = _jumpValidated && absSpeed > _jumpSpeedMax * 1.03;
            if (down)
                up = false;
        }

        if (RunningPastGate(car))
            (up, down, handb) = (false, true, true);

        var nearGate = false;

        if (_goalKind == GoalKind.Gate)
        {
            var gd = DistXZ(car.Position.X, car.Position.Z, _goalX, _goalZ);
            if (gd < _gateMinDist)
                _gateMinDist = gd;
            nearGate = gd < absSpeed * 25 + 1200;
            if (_gateMinDist < 4000 && gd > _gateMinDist + 3000)
                _gateMissed = true;

            if (_gateMissed && _progressSeg >= _route.Count - 2 && gd > 4000)
            {
                _hasRoute = false;
                // The replacement route must get a fresh approach before it can be missed.
                _gateMinDist = gd;
                _gateMissed = false;
            }
        }

        _status = _jumpActive && _planToLip ? NavigationStatus.ApproachingJump : NavigationStatus.Driving;
        var hairpinReverse = false;

        if (maxTurnAhead > 120 && Math.Abs(off) > 120 && absSpeed < 200 && !(_recoverActive || _stagingActive))
        {
            var yawRadH = (double)car.Rotation.Xz.Degrees * Math.PI / 180;
            var fwdXh = -Math.Sin(yawRadH);
            var fwdZh = Math.Cos(yawRadH);
            hairpinReverse = !SegmentClear(
                (car.Position.X, ApproxPosSpaceY(car), car.Position.Z),
                (car.Position.X + (fix64)(fwdXh * 1500), ApproxPosSpaceY(car), car.Position.Z + (fix64)(fwdZh * 1500)),
                car
            );
        }

        var revNeeded = (hairpinReverse || _recoverActive) && Math.Abs(off) > 120 && absSpeed < 200;

        if (revNeeded && !_revLatched)
        {
            _revLatched = true;
            _revLatchedLeft = off < 0;
        }

        if (!revNeeded)
            _revLatched = false;

        if (revNeeded)
        {
            return new NavigationDecision(
                false,
                true,
                _revLatchedLeft,
                !_revLatchedLeft,
                false,
                _status,
                false,
                nearGate,
                _gateMissed,
                HasPowerRoute(car, intent)
            );
        }

        return new NavigationDecision(
            up,
            down,
            left,
            right,
            handb,
            _status,
            false,
            nearGate,
            _gateMissed,
            HasPowerRoute(car, intent)
        );
    }

    private void UpdateSnapshot(BackendCar? car, NavigationIntent intent)
    {
        if (_slot < 0)
            return;

        if (!Nav.Snapshots.TryGetValue(_slot, out var snap))
        {
            snap = new NavigationSnapshotData();
            Nav.Snapshots[_slot] = snap;
        }

        _snap = snap;
        snap.Status = _status;
        snap.Target = _statusTarget;
        snap.RouteCost = (long)_routeCost;
        snap.TargetSpeed = _targetSpeedNow;
        snap.RejectionReason = _unreachable ? _unreachableReason : "";
        snap.Revision = Nav.Revision;

        if (_snapRouteFor != _route || _snapRouteRevision != Nav.Revision)
        {
            _snapRouteFor = _route;
            _snapRouteRevision = Nav.Revision;
            var pts = new (float X, float Y, float Z)[_route.Count];
            for (var i = 0; i < _route.Count; i++)
                pts[i] = ((float)_route[i].X, (float)_route[i].Y, (float)_route[i].Z);
            snap.Route = pts;
        }

        snap.JumpArc = _arcScratch.Count == 0 ? [] : _arcScratch.ToArray();
        snap.SpeedFraction = car is not null ? (float)(_targetSpeedNow / Math.Max(MaxSpeed(car), 1)) : 0;
        snap.GateCross = _chosenKind == GoalKind.Gate ? ((float)_chosenX, (float)_chosenY, (float)_chosenZ) : default;
        snap.InterceptCross = _goalKind == GoalKind.Intercept ? ((float)_goalX, (float)_goalY, (float)_goalZ) : default;
        snap.LandingRing = _jumpActive ? ((float)_jumpLanding.X, (float)_jumpLanding.Y, (float)_jumpLanding.Z) : default;
        snap.JumpLip = _jumpActive ? ((float)_jumpLip.X, (float)_jumpLip.Y, (float)_jumpLip.Z) : default;
        snap.JumpSpeedMin = _jumpActive ? (float)_jumpSpeedMin : 0;
        snap.JumpSpeedMax = _jumpActive ? (float)_jumpSpeedMax : 0;
        snap.JumpBoost = _jumpActive && _jumpBoost;
        snap.JumpSustainBoost = _jumpActive && _jumpSustainBoost;
        snap.LaunchOwner = _jumpActive ? _jumpCandidate.OwnerIndex : -1;
        snap.ExpectedLandingOwner = _jumpActive ? _jumpCandidate.LandingOwnerIndex : -1;
        snap.SearchStarts = _searchStarts;

        if (car is not null && _tick - _snapSupportTick >= 30)
        {
            _snapSupportTick = _tick;
            var supports = Nav.GetSupports(StageNavigation.CellOf(car.Position.X), StageNavigation.CellOf(car.Position.Z));
            var spts = new (float X, float Y, float Z)[supports.Count];
            for (var i = 0; i < supports.Count; i++)
                spts[i] = ((float)car.Position.X, (float)supports[i].Y, (float)car.Position.Z);
            snap.Supports = spts;
        }
    }
}
