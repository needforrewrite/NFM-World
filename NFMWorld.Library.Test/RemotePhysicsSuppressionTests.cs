using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.AI;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Rad;
using FixedMathSharp;

namespace NFMWorld.Library.Test;

// Lag-prediction races must not speculatively simulate remote cars: their
// authoritative state is applied by the host and only the drawn pose is
// extrapolated, so Drive/AI side effects would fire for a position nobody
// draws. With suppression off the old full simulation is unchanged.
[TestClass]
public class RemotePhysicsSuppressionTests
{
    private static readonly Guid LocalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly string CarName = $"remote-physics/{Guid.NewGuid():N}";

    [ClassInitialize]
    public static void InitSentry(TestContext _)
    {
        try
        {
            SentrySdk.Init(options =>
                {
                    options.Dsn = "https://public@localhost/1";
                    options.TracesSampleRate = 0;
                }
            );
        }
        catch (InvalidOperationException)
        {
        }

        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
    }

    private static ClientSidePlayerInfo Info(
        string name,
        bool isBot = false,
        bool isClient = false,
        Guid? id = null,
        Guid? owner = null
    )
        => new()
        {
            PlayerName = name,
            CarName = CarName,
            Color = default,
            IsBot = isBot,
            IsClientPlayer = isClient,
            Id = id ?? Guid.NewGuid(),
            OwnerId = owner ?? Guid.Empty
        };

    private static BackendStage CreateStage()
        => new BackendStage("remote-physics-test", new StageLoader());

    // A car suspended high above the ground: one driven tick must move it
    // (gravity), an undriven car stays exactly where it was put.
    private static BackendCar SuspendedCar(int im, bool isClient, int x)
    {
        var rad = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], CarName);
        var car = new BackendCar(rad, im, 0, 0, isClient);
        car.Position = new Vector3d(x, World.Ground - car.GroundAt - 20000, 0);

        return car;
    }

    private static ClientSidePlayer Player(
        ClientSidePlayerInfo info,
        int index,
        BackendCar? car = null,
        BaseAi? bot = null,
        bool isFake = false
    )
        => new(info, index, isFake) { Car = car, Bot = bot };

    private sealed class CountingBot : BaseAi
    {
        public int Runs { get; private set; }

        public override void RunAi() => Runs++;
    }

    [TestMethod]
    public void IsLocallySimulated_MatchesTheSendApplyRule()
    {
        var local = Player(Info("me", isClient: true, id: LocalId), 0);
        var remote = Player(Info("them", id: OtherId), 1);
        var ownedBot = Player(Info("mine", isBot: true, owner: LocalId), 2);
        var foreignBot = Player(Info("theirs", isBot: true, owner: OtherId), 3);
        var ownerlessBot = Player(Info("stray", isBot: true), 4);
        var fake = Player(Info("ball", id: OtherId), 5, isFake: true);

        Assert.IsTrue(PhysicsController.IsLocallySimulated(local, LocalId, spectating: false));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(remote, LocalId, spectating: false));
        Assert.IsTrue(PhysicsController.IsLocallySimulated(ownedBot, LocalId, spectating: false));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(foreignBot, LocalId, spectating: false));

        // An ownerless bot is driven by this build, so it counts as local - unless
        // spectating, where this client owns nothing and must never claim it.
        Assert.IsTrue(PhysicsController.IsLocallySimulated(ownerlessBot, LocalId, spectating: false));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(ownerlessBot, Guid.Empty, spectating: true));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(ownedBot, Guid.Empty, spectating: true));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(remote, Guid.Empty, spectating: true));

        // Gamemode-created cars are never relayed, so they simulate locally -
        // but while spectating every roster car is remote, fake or not, exactly
        // as the enabled receive path applies authoritative state for all of them.
        Assert.IsTrue(PhysicsController.IsLocallySimulated(fake, LocalId, spectating: false));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(fake, Guid.Empty, spectating: true));
        Assert.IsFalse(PhysicsController.IsLocallySimulated(local, Guid.Empty, spectating: true));
    }

    [TestMethod]
    public void IsLocallySimulatedInstance_DerivesSpectatingFromTheRoster()
    {
        var stage = CreateStage();
        var local = Player(Info("me", isClient: true, id: LocalId), 0);
        var ownerless = Player(Info("stray", isBot: true), 1);
        var remote = Player(Info("them", id: OtherId), 2);

        // A roster with a client player is not spectating: the ownerless bot
        // is this build's own, exactly as the sending loop treats it.
        var racing = new PhysicsController(new[] { local, ownerless, remote }, stage);
        Assert.IsTrue(racing.IsLocallySimulated(ownerless));
        Assert.IsFalse(racing.IsLocallySimulated(remote));

        // A roster without one is a spectator's: it owns no bot at all.
        var spectating = new PhysicsController(new[] { ownerless, remote }, stage);
        Assert.IsFalse(spectating.IsLocallySimulated(ownerless));
        Assert.IsFalse(spectating.IsLocallySimulated(remote));
    }

    private static void Tick(PhysicsController controller, int ticks)
    {
        var remaining = ticks;

        while (remaining != 0)
        {
            controller.GameTick();
            remaining--;
        }
    }

    [TestMethod]
    public void GameTick_Suppressed_RemoteCarAndAiStayStill_LocalAndOwnedSimulate()
    {
        var stage = CreateStage();
        var localCar = SuspendedCar(0, true, 0);
        var remoteCar = SuspendedCar(1, false, 200000);
        var ownedCar = SuspendedCar(2, false, 400000);
        var ownedBot = new CountingBot();
        var foreignBot = new CountingBot();
        var players = new[]
        {
            Player(Info("me", isClient: true, id: LocalId), 0, localCar),
            Player(Info("them", id: OtherId), 1, remoteCar),
            Player(Info("mine", isBot: true, owner: LocalId), 2, ownedCar, ownedBot),
            Player(Info("theirs", isBot: true, owner: OtherId), 3, SuspendedCar(3, false, 600000), foreignBot)
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };

        var localY = localCar.Position.Y;
        var remoteY = remoteCar.Position.Y;
        var ownedY = ownedCar.Position.Y;

        Tick(controller, 10);

        Assert.AreEqual(remoteY, remoteCar.Position.Y, "a remote car must not be driven");
        Assert.IsTrue(localCar.Position.Y > localY, "the local car still falls under gravity");
        Assert.IsTrue(ownedCar.Position.Y > ownedY, "an owned bot car still falls under gravity");
        Assert.AreEqual(0, foreignBot.Runs, "a remote bot must not run its AI");
        Assert.AreEqual(10, ownedBot.Runs, "an owned bot still runs its AI every tick");
    }

    [TestMethod]
    public void GameTick_Unsuppressed_RemoteCarAndAiSimulateAsBefore()
    {
        var stage = CreateStage();
        var remoteCar = SuspendedCar(0, false, 0);
        var foreignBot = new CountingBot();
        var players = new[]
        {
            Player(Info("me", isClient: true, id: LocalId), 0, SuspendedCar(1, true, 200000)),
            Player(Info("theirs", isBot: true, owner: OtherId), 1, remoteCar, foreignBot)
        };
        var controller = new PhysicsController(players, stage);

        Assert.IsFalse(controller.SuppressRemoteSimulation);
        var remoteY = remoteCar.Position.Y;

        Tick(controller, 10);

        Assert.IsTrue(remoteCar.Position.Y > remoteY, "without suppression a remote car is driven as before");
        Assert.AreEqual(10, foreignBot.Runs, "without suppression a remote bot runs its AI as before");
    }

    [TestMethod]
    public void GameTick_Suppressed_SpectatorSimulatesNothing()
    {
        var stage = CreateStage();
        var remoteCar = SuspendedCar(0, false, 0);
        var ownerlessCar = SuspendedCar(1, false, 200000);
        var strayBot = new CountingBot();
        var players = new[]
        {
            Player(Info("them", id: OtherId), 0, remoteCar),
            Player(Info("stray", isBot: true), 1, ownerlessCar, strayBot)
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };

        var remoteY = remoteCar.Position.Y;
        var ownerlessY = ownerlessCar.Position.Y;

        Tick(controller, 10);

        Assert.AreEqual(remoteY, remoteCar.Position.Y, "a spectator must not drive a remote car");
        Assert.AreEqual(ownerlessY, ownerlessCar.Position.Y, "a spectator must not claim an ownerless bot");
        Assert.AreEqual(0, strayBot.Runs, "a spectator must not run a bot AI");
    }

    private sealed class PhysicsGamemode : BaseClientGamemode
    {
        private readonly bool _registerInBegin;

        public PhysicsGamemode(BackendStage stage, bool registerInBegin)
            : base(
                new ClientGamemodeParameters
                {
                    Players = new[]
                    {
                        Info("me", isClient: true, id: LocalId),
                        Info("mine", isBot: true, owner: LocalId),
                        Info("them", id: OtherId)
                    }
                },
                new BackendGamemodeContext { CurrentStage = stage, RaceState = RaceState.InProgress }
            )
        {
            _registerInBegin = registerInBegin;

            if (!registerInBegin)
            {
                Physics = new PhysicsController(Players, CurrentStage);
                RegisterPhysicsController(Physics);
            }
        }

        public PhysicsController? Physics { get; private set; }

        public override string GamemodeId => "test/remote-physics";

        public override void Begin()
        {
            base.Begin();

            if (_registerInBegin)
            {
                Physics = new PhysicsController(Players, CurrentStage);
                RegisterPhysicsController(Physics);
            }
        }
    }

    [TestMethod]
    public void SuppressRemoteSimulation_SetAfterRegistrationForwardsToController()
    {
        var gamemode = new PhysicsGamemode(CreateStage(), registerInBegin: false);

        Assert.IsFalse(gamemode.SuppressRemoteSimulation);
        Assert.IsFalse(gamemode.Physics!.SuppressRemoteSimulation);

        gamemode.SuppressRemoteSimulation = true;
        Assert.IsTrue(gamemode.Physics!.SuppressRemoteSimulation);

        gamemode.SuppressRemoteSimulation = false;
        Assert.IsFalse(gamemode.Physics!.SuppressRemoteSimulation);
    }

    [TestMethod]
    public void SuppressRemoteSimulation_SetBeforeBeginAppliesOnRegistration()
    {
        var gamemode = new PhysicsGamemode(CreateStage(), registerInBegin: true);
        gamemode.SuppressRemoteSimulation = true;

        gamemode.Begin();

        Assert.IsTrue(gamemode.Physics!.SuppressRemoteSimulation);
    }

    [TestMethod]
    public void GamemodeIsLocallySimulated_UsesTheSameRule()
    {
        var gamemode = new PhysicsGamemode(CreateStage(), registerInBegin: false);

        Assert.IsTrue(gamemode.IsLocallySimulated(gamemode.Players[0]));
        Assert.IsTrue(gamemode.IsLocallySimulated(gamemode.Players[1]));
        Assert.IsFalse(gamemode.IsLocallySimulated(gamemode.Players[2]));
    }

    // Real cars, overlapped the way CarPhysicsCollisionTests overlaps them:
    // the heavy car's rear wheels meet the light car's front wheels. The
    // heavy car carries the speed, so it dominates whichever direction it
    // collides in. Collide marks Lastcolido on the other car when the client
    // car is the subject, and on itself when the other car is the client car,
    // which makes the direction a collision ran observable after the tick.
    private static BackendCar RealCar(int im, bool isClient, string name)
    {
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{name}.rad"), name);
        var car = new BackendCar(rad, im, 0, 0, isClient);
        car.CarPhysics.Stat = car.Stats = car.Stats with { OffRoadGrip = Fixed64.One };

        return car;
    }

    private static (BackendCar Heavy, BackendCar Light) OverlappingPair(bool heavyIsClient)
    {
        var heavy = RealCar(0, heavyIsClient, "drmonster");
        var light = RealCar(1, !heavyIsClient, "2000tornados");
        ((ContO)light).Z = ((ContO)heavy).Z - 90;
        heavy.CarPhysics.Speed = 300;
        heavy.CarPhysics.Scz[0] = 300;
        heavy.CarPhysics.Scz[1] = 300;
        heavy.CarPhysics.Scz[2] = 300;
        heavy.CarPhysics.Scz[3] = 300;

        return (heavy, light);
    }

    private static (Fixed64[] Scx, Fixed64[] Scy, Fixed64[] Scz, int Damage, int Credit, int Lastcolido) Snapshot(BackendCar car)
    {
        var physics = car.CarPhysics;

        return (
            new[] { physics.Scx[0], physics.Scx[1], physics.Scx[2], physics.Scx[3] },
            new[] { physics.Scy[0], physics.Scy[1], physics.Scy[2], physics.Scy[3] },
            new[] { physics.Scz[0], physics.Scz[1], physics.Scz[2], physics.Scz[3] },
            physics.DamagePoints,
            physics.LastDamageFrom,
            physics.Lastcolido);
    }

    [TestMethod]
    public void BatchedRenderFramesStillAdvanceOneContactPosePerPhysicsTick()
    {
        var car = SuspendedCar(0, false, 0);
        var predictor = new RemotePosePredictor();
        var step = TimeSpan.FromSeconds(1d / Physics.TargetTps);
        predictor.Push(new RemotePoseSnapshot(default, TimeSpan.Zero, TimeSpan.Zero));
        predictor.Push(new RemotePoseSnapshot(new RemotePose(100, 0, 0, 0, 0, 0), step, step));
        var last = 0d;

        foreach (var wallTick in new[] { 1, 3, 3, 5, 5, 6 })
        {
            Assert.IsTrue(predictor.TrySampleTick(car, step * wallTick, out var shown, out _));
            Assert.AreEqual(100, (double)shown.X - last, 4, $"wall tick {wallTick}");
            Assert.AreEqual(shown, car.RemoteCollisionPose!.Value);
            last = (double)shown.X;
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PredictedContactCarriesBothSidesOfTheSingleplayerImpulseUntilOwnerResponds(bool localAttacker)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(localAttacker);
        var (fullHeavy, fullLight) = OverlappingPair(localAttacker);

        foreach (var car in new[] { heavy, light, fullHeavy, fullLight })
        {
            car.Drive(stage);
            car.Position = new Vector3d(0, -1000, car.CarPhysics.Im == 0 ? 0 : -90);
            var speed = car.CarPhysics.Im == 0 ? 300 : -100;
            car.CarPhysics.Speed = speed;
            for (var i = 0; i < 4; ++i)
                car.CarPhysics.Scz[i] = speed;
        }

        var local = localAttacker ? heavy : light;
        var remote = localAttacker ? light : heavy;
        var fullLocal = localAttacker ? fullHeavy : fullLight;
        var fullRemote = localAttacker ? fullLight : fullHeavy;
        var predictor = new RemotePosePredictor();
        var age = TimeSpan.FromMilliseconds(64);
        var step = TimeSpan.FromSeconds(1d / Physics.TargetTps);
        var before = CarFrame.Create(remote);
        predictor.SnapTo(RemotePoseSnapshot.FromCarFrame(before, TimeSpan.Zero, age, age));
        Assert.IsTrue(predictor.TrySampleTick(remote, age, out var start, out _));

        fullHeavy.Collide(fullLight, stage);
        Assert.IsTrue(heavy.CarPhysics.CollideLocalSide(heavy, light, stage, localAttacker));
        CollectionAssert.AreEqual(Snapshot(fullLocal).Scz, Snapshot(local).Scz);
        CollectionAssert.AreEqual(Snapshot(fullLocal).Scy, Snapshot(local).Scy);
        Assert.AreEqual(fullLocal.CarPhysics.DamagePoints, local.CarPhysics.DamagePoints);
        Assert.AreEqual(before.CarPosition.Z, remote.Position.Z);
        Assert.AreEqual(before.Damage, remote.CarPhysics.DamagePoints);
        Assert.AreNotEqual(remote.CarPhysics.SummedWheelVelocity.Z, fullRemote.CarPhysics.SummedWheelVelocity.Z);

        // A packet still in flight at impact cannot describe the other owner's reaction.
        predictor.Push(RemotePoseSnapshot.FromCarFrame(before, step, age + step, age));
        Assert.IsTrue(predictor.TrySampleTick(remote, age + step, out var after, out _));
        fullRemote.Drive(stage);
        Assert.AreEqual(
            (double)fullRemote.Position.Z,
            (double)after.Z,
            1,
            $"contact at {start.Z}, wheels after Drive {fullRemote.CarPhysics.Scz}"
        );
        Assert.AreEqual(before.WheelVelocities.Scz[0], remote.CarPhysics.Scz[0]);

        var stopped = before;
        stopped.CarPosition.Z = after.Z;
        stopped.WheelVelocities = default;
        predictor.Push(RemotePoseSnapshot.FromCarFrame(stopped, age + step, age + step * 2, step));
        Assert.IsTrue(predictor.TrySampleTick(remote, age + step * 2, out var settled, out _));
        Assert.AreEqual((double)after.Z, (double)settled.Z, 0.01, "owner's post-hit wheels take over");

        predictor.SnapTo(new RemotePoseSnapshot(default, TimeSpan.Zero, age + step * 3));
        Assert.IsTrue(predictor.TrySampleTick(remote, age + step * 3, out var reset, out _));
        Assert.AreEqual(Fixed64.Zero, reset.Z);
    }

    [TestMethod]
    public void ContactProjectsOppositeAxleAccelerationEvenWhenMeanSpeedIsConstant()
    {
        var car = RealCar(0, false, "2000tornados");
        var p = car.CarPhysics;
        var step = TimeSpan.FromSeconds(1d / Physics.TargetTps);
        var predictor = new RemotePosePredictor();
        for (var i = 0; i < 4; i++)
            p.Scz[i] = i < 2 ? 40 : 220;
        predictor.SnapTo(RemotePoseSnapshot.FromCarFrame(CarFrame.Create(car), TimeSpan.Zero, step * 4, step * 4));
        for (var i = 0; i < 4; i++)
            p.Scz[i] += i < 2 ? 6 : -6;
        predictor.Push(RemotePoseSnapshot.FromCarFrame(CarFrame.Create(car), step, step * 5, step * 4));
        Assert.IsTrue(predictor.TrySampleTick(car, step * 5, out _, out _));
        var x = p.Scx;
        var z = p.Scz;
        predictor.GetContactWheels(ref x, ref z);
        Assert.AreEqual(70, (double)z[1], 0.001);
        Assert.AreEqual(190, (double)z[2], 0.001);
        Assert.AreEqual((Fixed64)214, p.Scz[2]);
    }

    [TestMethod]
    [DataRow(100)]
    [DataRow(-100)]
    public void RemoteImpactPredictsSingleplayerSpinUntilOwnerResponse(int impulse)
    {
        var stage = CreateStage();
        var car = RealCar(0, false, "2000tornados");
        car.Position = new Vector3d(0, -1000, 0);
        var p = car.CarPhysics;
        var predictor = new RemotePosePredictor();
        var step = TimeSpan.FromSeconds(1d / Physics.TargetTps);
        var frame = CarFrame.Create(car);
        predictor.SnapTo(RemotePoseSnapshot.FromCarFrame(frame, TimeSpan.Zero, step * 4, step * 4));
        Assert.IsTrue(predictor.TrySampleTick(car, step * 4, out _, out _));
        var z = p.Scz;
        z[0] = impulse;
        z[1] = -impulse;
        predictor.RecordImpact(p.Scx, z, 0, p);
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, step, step * 5, step * 4));
        Assert.IsTrue(predictor.TrySampleTick(car, step * 5, out var shown, out _));
        Assert.AreEqual(Fixed64.Zero, p.Scz[0]);
        Assert.AreEqual(Fixed64.Zero, car.Rotation.Xz.Degrees);
        p.Scz = z;
        car.Drive(stage);
        Assert.IsTrue(Fixed64.Abs(shown.Xz) > Fixed64.Half);
        Assert.AreEqual(0, (double)RemotePose.WrapAngleDegrees(shown.Xz - car.Rotation.Xz.Degrees), 0.001);

        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, step * 5, step * 6, step));
        Assert.IsTrue(predictor.TrySampleTick(car, step * 6, out var settled, out _));
        Assert.IsTrue(Fixed64.Abs(settled.Xz) < Fixed64.Abs(shown.Xz));
        Assert.AreEqual(Fixed64.Zero, predictor.ContactPose(settled).Xz);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GroundedImpactPredictionDecaysWheelsAndMovesLess(bool grounded)
    {
        var car = RealCar(0, false, "2000tornados");
        var p = car.CarPhysics;
        p.Mtouch = grounded;
        p.Speed = 0;
        var predictor = new RemotePosePredictor();
        var step = TimeSpan.FromSeconds(1d / Physics.TargetTps);
        var age = TimeSpan.FromMilliseconds(64);
        var frame = CarFrame.Create(car);
        predictor.SnapTo(RemotePoseSnapshot.FromCarFrame(frame, TimeSpan.Zero, age, age));
        Assert.IsTrue(predictor.TrySampleTick(car, age, out _, out _));

        var x = p.Scx;
        var z = p.Scz;
        for (var i = 0; i < 4; i++)
            z[i] = 100;
        predictor.RecordImpact(x, z, 0, p, (Fixed64)20);
        predictor.GetContactWheels(ref x, ref z);
        Assert.AreEqual(100, (double)z[0], 0.001, "the collision wheels are used first");

        Assert.IsTrue(predictor.TrySampleTick(car, age + step, out var first, out _));
        var afterX = p.Scx;
        var afterZ = p.Scz;
        predictor.GetContactWheels(ref afterX, ref afterZ);
        if (grounded)
            Assert.AreEqual(
                (double)((Fixed64)100 - (Fixed64)20 * Physics.PHYSICS_MULTIPLIER_F64),
                (double)afterZ[0],
                0.001
            );
        else
            Assert.AreEqual(100, (double)afterZ[0], 0.001);

        Assert.IsTrue(predictor.TrySampleTick(car, age + step * 2, out var second, out _));
        var secondMove = (double)(second.Z - first.Z);
        Assert.IsTrue(secondMove > 0);
        if (grounded)
            Assert.IsTrue(
                secondMove < (double)((Fixed64)100 * Physics.PHYSICS_MULTIPLIER_F64),
                "traction slows the predicted wheel"
            );
        else
            Assert.AreEqual((double)((Fixed64)100 * Physics.PHYSICS_MULTIPLIER_F64), secondMove, 0.01);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RemoteImpactUsesVisibleContactNotDelayedPosition(bool visibleContact)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: false);
        var contact = heavy.Position;
        var distant = contact with { Z = contact.Z - 600 };
        heavy.Position = visibleContact ? distant : contact;
        var received = heavy.Position;
        var shown = visibleContact ? contact : distant;
        heavy.RemoteCollisionPose = new RemotePose(shown.X, shown.Y, shown.Z, default, default, default);
        var crashes = 0;
        light.CarPhysics.SfxPlayCrash += (_, _) => crashes++;
        var players = new[]
        {
            Player(Info("me", isClient: true, id: LocalId), 1, light),
            Player(Info("them", id: OtherId), 0, heavy)
        };

        Tick(new PhysicsController(players, stage) { SuppressRemoteSimulation = true }, 3);

        Assert.AreEqual(visibleContact, light.CarPhysics.DamagePoints > 0);
        Assert.AreEqual(visibleContact, crashes > 0);
        Assert.AreEqual(received, heavy.Position);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void OneTickImpactOnlyRegistersOnScheduledCollisionPass(int leadingTicks)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: false);
        var far = new RemotePose(0, 0, 3000, default, default, default);
        heavy.RemoteCollisionPose = far;
        var players = new[]
        {
            Player(Info("them", id: OtherId), 0, heavy),
            Player(Info("me", isClient: true, id: LocalId), 1, light)
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };
        Tick(controller, leadingTicks);
        Assert.AreEqual(0, light.CarPhysics.DamagePoints);

        heavy.RemoteCollisionPose = null;
        controller.GameTick();
        heavy.RemoteCollisionPose = far;
        Tick(controller, 2 - leadingTicks);
        Assert.AreEqual(leadingTicks == 2, light.CarPhysics.DamagePoints > 0);
        Assert.AreEqual(leadingTicks == 2, light.CarPhysics.LastDamageFrom == heavy.CarPhysics.Im);
        Assert.AreEqual(0, heavy.CarPhysics.DamagePoints);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SustainedRemoteContactWaitsForScheduledDepth(bool localAttacker)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(localAttacker);
        var local = localAttacker ? heavy : light;
        var remote = localAttacker ? light : heavy;
        var players = new[]
        {
            Player(Info("me", isClient: true, id: LocalId), local.CarPhysics.Im, local),
            Player(Info("them", id: OtherId), remote.CarPhysics.Im, remote)
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };
        var contacts = 0;
        local.DamagedZ += (_, _, _) => contacts++;
        Tick(controller, 2);
        Assert.AreEqual(0, contacts);
        controller.GameTick();
        Assert.IsTrue(contacts > 0);
        var first = contacts;
        Tick(controller, 2);
        Assert.AreEqual(first, contacts);
    }

    [TestMethod]
    public void GameTick_Suppressed_RemoteAttackerDamagesOnlyLocalVictim()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: false);
        var before = Snapshot(heavy);
        var remoteEvents = 0;
        heavy.DamagedX += (_, _, _) => remoteEvents++;
        heavy.DamagedY += (_, _, _, _, _, _) => remoteEvents++;
        heavy.DamagedZ += (_, _, _) => remoteEvents++;
        heavy.Sparked += (_, _, _, _, _, _, _, _) => remoteEvents++;
        heavy.CarPhysics.SfxPlayCrash += (_, _) => remoteEvents++;
        var players = new[]
        {
            Player(Info("me", isClient: true, id: LocalId), 1, light),
            Player(Info("them", id: OtherId), 0, heavy)
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };

        Tick(controller, 3);

        Assert.AreEqual(0, remoteEvents, "a remote car must fire no damage, spark or crash events");
        CollectionAssert.AreEqual(before.Scx, Snapshot(heavy).Scx);
        CollectionAssert.AreEqual(before.Scy, Snapshot(heavy).Scy);
        CollectionAssert.AreEqual(before.Scz, Snapshot(heavy).Scz);
        Assert.AreEqual(before.Damage, heavy.CarPhysics.DamagePoints);
        Assert.AreEqual(before.Credit, heavy.CarPhysics.LastDamageFrom);
        Assert.AreEqual(0, heavy.CarPhysics.Lastcolido, "a remote left car must not collide");
        Assert.IsTrue(light.CarPhysics.DamagePoints > 0);
        Assert.AreEqual(heavy.CarPhysics.Im, light.CarPhysics.LastDamageFrom);
    }

    [TestMethod]
    public void GameTick_Suppressed_LocalLeftCollisionLeavesRemoteUntouched_LocalStillReacts()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: true);
        var before = Snapshot(light);
        var remoteEvents = 0;
        light.DamagedX += (_, _, _) => remoteEvents++;
        light.DamagedY += (_, _, _, _, _, _) => remoteEvents++;
        light.DamagedZ += (_, _, _) => remoteEvents++;
        light.Sparked += (_, _, _, _, _, _, _, _) => remoteEvents++;
        light.CarPhysics.SfxPlayCrash += (_, _) => remoteEvents++;
        var localReactions = 0;
        var audibleImpacts = 0;
        heavy.CarPhysics.SfxPlayCrash += (_, crash) =>
        {
            if (crash.Contact.Involves(0)
                && crash.Contact.Involves(1)
                && Math.Abs(crash.Strength / Physics.PHYSICS_MULTIPLIER) > 25)
                audibleImpacts++;
        };
        heavy.DamagedX += (_, _, _) => localReactions++;
        heavy.DamagedY += (_, _, _, _, _, _) => localReactions++;
        heavy.DamagedZ += (_, _, _) => localReactions++;
        var players = new[]
        {
            Player(Info("me", isClient: true, id: LocalId), 0, heavy),
            Player(Info("them", id: OtherId), 1, light)
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };

        Tick(controller, 3);

        Assert.AreEqual(0, remoteEvents, "subject-only resolution must fire no remote damage, spark or crash events");
        CollectionAssert.AreEqual(before.Scx, Snapshot(light).Scx, "remote wheel velocities must not change");
        CollectionAssert.AreEqual(before.Scy, Snapshot(light).Scy, "remote wheel velocities must not change");
        CollectionAssert.AreEqual(before.Scz, Snapshot(light).Scz, "remote wheel velocities must not change");
        Assert.AreEqual(before.Damage, light.CarPhysics.DamagePoints, "remote damage must not change");
        Assert.AreEqual(before.Credit, light.CarPhysics.LastDamageFrom, "remote damage credit must not change");
        Assert.AreEqual(before.Lastcolido, light.CarPhysics.Lastcolido, "remote Lastcolido must not change");
        Assert.IsTrue(localReactions > 0, "the local car still takes its collision response");
        Assert.IsTrue(audibleImpacts > 0, "pushing a stationary car must sound even when recoil is zero");
    }
}
