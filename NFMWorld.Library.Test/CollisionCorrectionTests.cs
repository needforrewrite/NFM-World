using NFMWorld.Sentry;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using FixedMathSharp;

namespace NFMWorld.Library.Test;

// Lag-prediction collision reconciliation: a mixed local/remote pair reports
// real wheel contact once per scheduled (21 Hz) pass, and the arbiter's
// historical correction re-runs the solver on the pre-impact frames during
// that same pass — applying only the local car's deltas onto its current
// state, after the cars have separated, without touching the remote car.
[TestClass]
public class CollisionCorrectionTests
{
    private static readonly Guid LocalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly string CarName = $"collision-correction/{Guid.NewGuid():N}";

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
        => new BackendStage("collision-correction-test", new StageLoader());

    private static BackendCar RealCar(int im, bool isClient, string name)
    {
        var rad = RadParser.ParseRad(TheVFS.VFS.ReadAllText($"data/models/nfmm/cars/{name}.rad"), name);
        var car = new BackendCar(rad, im, 0, 0, isClient);
        car.CarPhysics.Stat = car.Stats = car.Stats with { OffRoadGrip = Fixed64.One };

        return car;
    }

    // The heavy car carries the speed, so it dominates whichever side of the
    // pair it is on (as in RemotePhysicsSuppressionTests.OverlappingPair).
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

    private sealed class CorrectionGamemode : BaseClientGamemode
    {
        public CorrectionGamemode(BackendStage stage)
            : base(
                new ClientGamemodeParameters
                {
                    Players = new[]
                    {
                        Info("me", isClient: true, id: LocalId),
                        Info("them", id: OtherId)
                    }
                },
                new BackendGamemodeContext { CurrentStage = stage, RaceState = RaceState.InProgress }
            )
        {
            Physics = new PhysicsController(Players, CurrentStage);
            RegisterPhysicsController(Physics);
        }

        public PhysicsController Physics { get; }

        public override string GamemodeId => "test/collision-correction";
    }

    private static (BackendCar Local, BackendCar Remote) AttachPair(
        CorrectionGamemode gamemode,
        BackendCar heavy,
        BackendCar light,
        bool heavyIsLocal
    )
    {
        var local = heavyIsLocal ? heavy : light;
        var remote = heavyIsLocal ? light : heavy;
        gamemode.Players[0].Car = local;
        gamemode.Players[1].Car = remote;

        return (local, remote);
    }

    private static (Fixed64[] Scx, Fixed64[] Scy, Fixed64[] Scz, int Damage, int Credit, int Lastcolido)
        Snapshot(BackendCar car)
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

    private static void Tick(PhysicsController controller, int ticks)
    {
        var remaining = ticks;

        while (remaining != 0)
        {
            controller.GameTick();
            remaining--;
        }
    }

    private static void SentinelVelocities(BackendCar car, Fixed64 baseValue)
    {
        for (var i = 0; i < 4; i++)
        {
            car.CarPhysics.Scx[i] = baseValue + i;
            car.CarPhysics.Scy[i] = baseValue + 10 + i;
            car.CarPhysics.Scz[i] = baseValue + 20 + i;
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void HistoricalCorrection_AfterSeparation_AppliesLocalDeltaOnly(bool heavyIsLocal)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsLocal);
        var gamemode = new CorrectionGamemode(stage);
        var (local, remote) = AttachPair(gamemode, heavy, light, heavyIsLocal);
        gamemode.SuppressRemoteSimulation = true;

        var localFrame = CarFrame.Create(local);
        var remoteFrame = CarFrame.Create(remote);

        if (heavyIsLocal)
        {
            // A stationary victim gives the attacker no horizontal recoil damage.
            for (var i = 0; i < 4; i++)
                remoteFrame.WheelVelocities.Scz[i] = -250;
        }

        // Separate the cars and give each a distinct current state; the
        // correction must land on this state, not on the historical one.
        ((ContO)local).Z += 8000;
        ((ContO)remote).Z -= 8000;
        SentinelVelocities(local, 11);
        SentinelVelocities(remote, -7);
        local.CarPhysics.DamagePoints = 5;
        remote.CarPhysics.DamagePoints = 3;
        var localDamageBefore = local.CarPhysics.DamagePoints;

        var reports = 0;
        gamemode.CollisionReported = (_, _, _, _) => reports++;

        bool? applied = null;
        (Fixed64[] Scx, Fixed64[] Scy, Fixed64[] Scz, int Damage, int Credit, int Lastcolido)? localBeforeApply = null;
        (Fixed64[] Scx, Fixed64[] Scy, Fixed64[] Scz, int Damage, int Credit, int Lastcolido)? localAtApply = null;
        (Fixed64[] Scx, Fixed64[] Scy, Fixed64[] Scz, int Damage, int Credit, int Lastcolido)? remoteAtApply = null;
        var reportsAtApply = -1;

        gamemode.BeforeCollisionPass = () =>
        {
            var localBefore = Snapshot(local);
            var remoteBefore = Snapshot(remote);
            var posBefore = local.Position;

            applied = gamemode.ApplyCollisionCorrection(local, remote, localFrame, remoteFrame, heavyIsLocal);

            localBeforeApply = localBefore;
            localAtApply = Snapshot(local);
            remoteAtApply = remoteBefore;
            Assert.AreEqual(posBefore, local.Position, "the current local position is preserved");
            CollectionAssert.AreEqual(remoteBefore.Scx, Snapshot(remote).Scx);
            CollectionAssert.AreEqual(remoteBefore.Scy, Snapshot(remote).Scy);
            CollectionAssert.AreEqual(remoteBefore.Scz, Snapshot(remote).Scz);
            Assert.AreEqual(remoteBefore.Damage, remote.CarPhysics.DamagePoints);
            Assert.AreEqual(remoteBefore.Credit, remote.CarPhysics.LastDamageFrom);
            Assert.AreEqual(remoteBefore.Lastcolido, remote.CarPhysics.Lastcolido);
            reportsAtApply = reports;
        };

        Tick(gamemode.Physics, 3);

        Assert.IsTrue(applied == true, "the correction applies inside the scheduled pass");
        Assert.IsTrue(
            localAtApply!.Value.Damage > localBeforeApply!.Value.Damage,
            "the historical hit damages the local car onto its current damage"
        );
        Assert.IsTrue(
            localAtApply.Value.Damage > localDamageBefore,
            "the historical damage delta lands on the current damage total"
        );
        var velocityChanged = false;
        for (var i = 0; i < 4; i++)
            velocityChanged |= localAtApply.Value.Scx[i] != localBeforeApply.Value.Scx[i]
                               || localAtApply.Value.Scy[i] != localBeforeApply.Value.Scy[i]
                               || localAtApply.Value.Scz[i] != localBeforeApply.Value.Scz[i];
        Assert.IsTrue(velocityChanged, "the historical hit changes the local car's wheel velocities");
        Assert.AreEqual(3, remoteAtApply!.Value.Damage, "the remote car's damage is untouched");
        CollectionAssert.AreEqual(
            remoteAtApply.Value.Scx,
            Snapshot(remote).Scx,
            "the remote car is not mutated by the correction"
        );
        Assert.AreEqual(0, reportsAtApply, "applying a correction emits no report");
        Assert.AreEqual(0, reports, "separated cars report no contact on the pass");
        Assert.IsTrue(
            Fixed64.Abs(((ContO)local).Z - localFrame.CarPosition.Z) > 4000,
            "the local car was not snapped back to the historical position"
        );
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GameTick_ReportsRealWheelContactOnceOnScheduledPass(bool heavyIsLocal)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsLocal);
        var local = heavyIsLocal ? heavy : light;
        var remote = heavyIsLocal ? light : heavy;
        var players = new[]
        {
            new ClientSidePlayer(Info("me", isClient: true, id: LocalId), 0, false) { Car = local },
            new ClientSidePlayer(Info("them", id: OtherId), 1, false) { Car = remote }
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };
        var reports = new List<(BackendCar Local, BackendCar Remote, bool LocalDominant)>();
        controller.CollisionReported = (l, r, dominant, _) => reports.Add((l, r, dominant));

        Tick(controller, 2);
        Assert.AreEqual(0, reports.Count, "no report before the scheduled collision pass");

        controller.GameTick();
        Assert.AreEqual(1, reports.Count, "exactly one report across all contacting wheels");
        Assert.AreSame(local, reports[0].Local);
        Assert.AreSame(remote, reports[0].Remote);
        Assert.AreEqual(
            heavyIsLocal,
            reports[0].LocalDominant,
            "dominance follows the heavy car, whichever side owns it"
        );
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void StationaryVictim_PredictedPushMatchesVictimCrashStrength(bool sideways)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(true);
        var attacker = CarFrame.Create(heavy);
        var victim = CarFrame.Create(light);
        // Isolate one pushing wheel: a second wheel could recoil against the first one's push.
        attacker.WheelVelocities = default;
        if (sideways)
            attacker.WheelVelocities.Scx[2] = 300;
        else
            attacker.WheelVelocities.Scz[2] = 300;
        var strongest = 0f;
        void Observe(object? _, CrashSoundEvent crash) => strongest = Math.Max(strongest, Math.Abs(crash.Strength));
        heavy.CarPhysics.SfxPlayCrash += Observe;
        heavy.CarPhysics.ApplyHistoricalCollisionDelta(heavy, light, attacker, victim, true, stage);
        var predicted = strongest;
        Assert.AreEqual(0, heavy.CarPhysics.DamagePoints);
        Assert.AreEqual(0, light.CarPhysics.DamagePoints);

        strongest = 0;
        var (fullHeavy, fullLight) = OverlappingPair(false);
        fullLight.CarPhysics.SfxPlayCrash += Observe;
        fullLight.CarPhysics.ApplyHistoricalCollisionDelta(fullLight, fullHeavy, victim, attacker, false, stage);
        Assert.IsTrue(fullLight.CarPhysics.DamagePoints > 0);
        Assert.IsTrue(strongest > 0);
        Assert.AreEqual(strongest, predicted);
    }

    [TestMethod]
    public void OverlapWithoutImpulseDoesNotConsumeAnImpactReport()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(false);
        var mode = new CorrectionGamemode(stage) { SuppressRemoteSimulation = true };
        AttachPair(mode, heavy, light, false);
        var reports = 0;
        mode.CollisionReported = (_, _, _, _) => reports++;
        Tick(mode.Physics, 2);
        // Keep the dominant car's speed but match wheel velocities. Dr Monster has no passive lift.
        heavy.CarPhysics.Scx = light.CarPhysics.Scx = default;
        heavy.CarPhysics.Scz = light.CarPhysics.Scz = default;
        mode.Physics.GameTick();
        Assert.AreEqual(0, reports);
        Assert.AreEqual(0, light.CarPhysics.DamagePoints);
    }

    [TestMethod]
    public void GameTick_ProximityWithoutWheelContact_ReportsNothing()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: false);
        // Within the proximity radius but beyond wheel contact.
        ((ContO)light).Z -= 600;
        var players = new[]
        {
            new ClientSidePlayer(Info("me", isClient: true, id: LocalId), 1, false) { Car = light },
            new ClientSidePlayer(Info("them", id: OtherId), 0, false) { Car = heavy }
        };
        var controller = new PhysicsController(players, stage) { SuppressRemoteSimulation = true };
        var reports = 0;
        controller.CollisionReported = (_, _, _, _) => reports++;

        Tick(controller, 3);

        Assert.AreEqual(0, reports, "proximity alone must not report a collision");
        Assert.AreEqual(0, light.CarPhysics.DamagePoints);
    }

    [TestMethod]
    [DataRow(true, false, 0, false)]
    [DataRow(false, false, 0, false)]
    [DataRow(true, true, 0, false)]
    [DataRow(true, true, 400, false)]
    [DataRow(true, true, -1, false)]
    [DataRow(true, true, 400, true)]
    public void PredictedPush_ReplacesOnlyItsOwnDamage(bool paired, bool alreadyDamaged, int error, bool repair)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(true);
        var mode = new CorrectionGamemode(stage) { SuppressRemoteSimulation = true };
        AttachPair(mode, heavy, light, true);
        var gm = new CollisionReconciler();
        gm.RegisterPlayer(LocalId, LocalId, (double)heavy.Stats.Moment);
        gm.RegisterPlayer(OtherId, OtherId, (double)light.Stats.Moment);
        var attacker = CarFrame.Create(heavy);
        attacker.WheelVelocities = default;
        attacker.WheelVelocities.Scz[2] = 300;
        var opponent = CarFrame.Create(light);
        var predicted = opponent;
        for (var i = 0; i < 4; i++)
            opponent.WheelVelocities.Scz[i] = -250;
        gm.RecordState(LocalId, 10, 1000, 1, 0, attacker);
        gm.RecordState(OtherId, 8, 1000, 2, 0, opponent);
        Tick(mode.Physics, 2);
        heavy.CarPhysics.DamagePoints = 0;
        Assert.IsTrue(
            heavy.CarPhysics.ApplyHistoricalCollisionDelta(
                heavy,
                light,
                attacker,
                alreadyDamaged ? opponent : predicted,
                true,
                stage
            )
        );
        var before = Snapshot(heavy);
        Assert.AreEqual(alreadyDamaged, before.Damage > 0);
        var report = new C2S_CollisionReport
        {
            PlayerId = LocalId, OtherId = OtherId, Generation = 1, OtherGeneration = 2,
            Tick = 10, OtherTick = 8, ServerTimeMs = 1000, LocalDominant = true
        };
        var ledger = new CollisionLedger();
        var predictedPoints = before.Damage + error;
        ledger.Record(ref report, new(predictedPoints, heavy.CarPhysics.RepairRevision));
        heavy.CarPhysics.DamagePoints = predictedPoints;
        if (repair)
            heavy.CarPhysics.FinishedFix();
        heavy.CarPhysics.DamagePoints += 67;
        var dents = 0;
        heavy.DamagedZ += (_, _, _) => dents++;
        gm.Submit(report, LocalId, 1010);
        var replies = paired ? gm.Submit(new C2S_CollisionReport
        {
            PlayerId = OtherId, OtherId = LocalId, Generation = 2, OtherGeneration = 1,
            Tick = 8, OtherTick = 10, ServerTimeMs = 1000, Sequence = 1
        }, OtherId, 1020) : gm.Expire(1250);
        var result = replies.Single(r => r.PlayerId == LocalId);
        var checkedPass = false;
        mode.BeforeCollisionPass = () =>
        {
            Assert.AreEqual(!repair && (!alreadyDamaged || error != 0), ledger.TryApply(mode, heavy, light, result, 1280));
            var after = Snapshot(heavy);
            Assert.AreEqual(0, dents);
            if (alreadyDamaged)
                Assert.AreEqual(repair ? 67 : before.Damage + 67, after.Damage);
            else
                Assert.IsTrue(after.Damage > 67);
            CollectionAssert.AreEqual(before.Scx, after.Scx);
            CollectionAssert.AreEqual(before.Scy, after.Scy);
            CollectionAssert.AreEqual(before.Scz, after.Scz);
            Assert.IsFalse(ledger.TryApply(mode, heavy, light, result, 1281));
            Assert.AreEqual(after.Damage, heavy.CarPhysics.DamagePoints);
            checkedPass = true;
        };
        mode.Physics.GameTick();
        Assert.IsTrue(checkedPass);
    }

    [TestMethod]
    [DataRow(80, 5, false)]
    [DataRow(80, -7, false)]
    [DataRow(80, 0, false)]
    [DataRow(80, 300, false)]
    [DataRow(181, 5, false)]
    [DataRow(80, 5, true)]
    public void MatchedImpulse_CorrectsRecentWheelsOnce(int age, int error, bool repaired)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(false);
        var mode = new CorrectionGamemode(stage) { SuppressRemoteSimulation = true };
        AttachPair(mode, heavy, light, false);
        var attacker = CarFrame.Create(heavy);
        var victim = CarFrame.Create(light);
        Tick(mode.Physics, 2);

        var initial = Snapshot(light);
        var damage = light.CarPhysics.DamagePoints;
        Assert.IsTrue(light.CarPhysics.ApplyHistoricalCollisionDelta(light, heavy, victim, attacker, false, stage));
        var impulse = new PhysicsController.WheelImpulse();

        for (var i = 0; i < 4; i++)
        {
            impulse.X[i] = light.CarPhysics.Scx[i] - initial.Scx[i];
            impulse.Z[i] = light.CarPhysics.Scz[i] - initial.Scz[i] - error;
        }

        var ledger = new CollisionLedger();
        var report = new C2S_CollisionReport { PlayerId = LocalId, OtherId = OtherId, ServerTimeMs = 1000 };
        ledger.Record(
            ref report,
            new(
                light.CarPhysics.DamagePoints - damage,
                light.CarPhysics.RepairRevision,
                impulse
            )
        );
        var result = new NFMWorldLibrary.Multiplayer.Packets.S2C.S2C_CollisionResolution
        {
            EncounterId = 1, PlayerId = LocalId, OtherId = OtherId, ServerTimeMs = 1000,
            MatchedSequence = report.Sequence, HasImpactFrames = true, LocalFrame = victim, OtherFrame = attacker
        };
        if (repaired)
            light.CarPhysics.FinishedFix();
        ((ContO)light).Z += 8000;
        SentinelVelocities(light, 25);
        var before = Snapshot(light);
        var remote = Snapshot(heavy);
        var expected = repaired || age > CollisionReconciler.BufferMs ? Fixed64.Zero
            : Fixed64.Clamp(error, -light.Stats.Grip, light.Stats.Grip);
        var checkedPass = false;
        mode.BeforeCollisionPass = () =>
        {
            var position = light.Position;
            Assert.AreEqual(expected != Fixed64.Zero, ledger.TryApply(mode, light, heavy, result, 1000 + age));
            Assert.IsFalse(ledger.TryApply(mode, light, heavy, result, 1001 + age));
            Assert.AreEqual(position, light.Position);
            var after = Snapshot(light);
            Assert.AreEqual(before.Damage, after.Damage);
            CollectionAssert.AreEqual(before.Scx, after.Scx);
            CollectionAssert.AreEqual(before.Scy, after.Scy);
            CollectionAssert.AreEqual(remote.Scz, Snapshot(heavy).Scz);
            for (var i = 0; i < 4; i++)
                Assert.AreEqual((double)expected, (double)(after.Scz[i] - before.Scz[i]), 0.0001);
            checkedPass = true;
        };
        mode.Physics.GameTick();
        Assert.IsTrue(checkedPass);
    }

    [TestMethod]
    public void EqualMeanWithWrongWheelDistribution_CorrectsYawWithoutTranslationOrLift()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(false);
        var attacker = CarFrame.Create(heavy);
        var victim = CarFrame.Create(light);
        var p = light.CarPhysics;
        Assert.IsTrue(p.ApplyHistoricalCollisionDelta(light, heavy, victim, attacker, false, stage));
        var predicted = PhysicsController.WheelImpulse.Since(p, victim.WheelVelocities.Scx, victim.WheelVelocities.Scz);
        predicted.Z[0] += 10;
        predicted.Z[1] -= 10;
        predicted.X[2] -= 4;
        predicted.X[3] += 4;
        var damage = p.DamagePoints;
        SentinelVelocities(light, 10);
        var before = Snapshot(light);
        var total = p.SummedWheelVelocity;
        Assert.IsTrue(
            p.ApplyHistoricalCollisionDelta(
                light,
                heavy,
                victim,
                attacker,
                false,
                stage,
                new PhysicsController.PredictedImpact(damage, p.RepairRevision, predicted)
            )
        );
        Assert.AreEqual(before.Scz[0] - 10, p.Scz[0]);
        Assert.AreEqual(before.Scz[1] + 10, p.Scz[1]);
        Assert.AreEqual(before.Scx[2] + 4, p.Scx[2]);
        Assert.AreEqual(before.Scx[3] - 4, p.Scx[3]);
        Assert.AreEqual(total, p.SummedWheelVelocity);
        CollectionAssert.AreEqual(before.Scy, Snapshot(light).Scy);
        Assert.AreEqual(damage, p.DamagePoints);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(67)]
    public void PhantomImpact_ReversesPredictedDamageAndWheelImpulse(int existingDamage)
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(false);
        var mode = new CorrectionGamemode(stage) { SuppressRemoteSimulation = true };
        AttachPair(mode, heavy, light, false);
        var localFrame = CarFrame.Create(light);
        var remoteFrame = CarFrame.Create(heavy);
        remoteFrame.CarPosition.Z += 8000;

        var p = light.CarPhysics;
        p.DamagePoints = existingDamage + 557;
        p.LastDamageFrom = heavy.CarPhysics.Im;
        var rejected = new PhysicsController.WheelImpulse();

        for (var i = 0; i < 4; i++)
        {
            rejected.X[i] = 10 + i;
            rejected.Z[i] = 20 + i;
        }

        var prediction = new PhysicsController.PredictedImpact(
            557,
            p.RepairRevision,
            rejected
        ) { CreditBefore = existingDamage == 0 ? -1 : heavy.CarPhysics.Im };
        var checkedPass = false;
        mode.BeforeCollisionPass = () =>
        {
            var before = Snapshot(light);
            Assert.IsTrue(
                p.ApplyHistoricalCollisionDelta(
                    light,
                    heavy,
                    localFrame,
                    remoteFrame,
                    false,
                    stage,
                    prediction
                )
            );
            Assert.AreEqual(existingDamage, p.DamagePoints);
            Assert.AreEqual(
                existingDamage == 0 ? -1 : heavy.CarPhysics.Im,
                p.LastDamageFrom
            );

            for (var i = 0; i < 4; i++)
            {
                Assert.AreEqual(before.Scx[i] - rejected.X[i], p.Scx[i]);
                Assert.AreEqual(before.Scz[i] - rejected.Z[i], p.Scz[i]);
            }

            CollectionAssert.AreEqual(before.Scy, Snapshot(light).Scy);
            checkedPass = true;
        };
        Tick(mode.Physics, 3);
        Assert.IsTrue(checkedPass);
    }

    [TestMethod]
    public void MissingOwnerReplaysHistoricalImpactOnceDespiteDuplicateDelivery()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(false);
        var gm = new CollisionReconciler();
        gm.RegisterPlayer(OtherId, OtherId, (double)heavy.Stats.Moment);
        gm.RegisterPlayer(LocalId, LocalId, (double)light.Stats.Moment);
        gm.RecordState(OtherId, 10, 1000, 1, 0, CarFrame.Create(heavy));
        gm.RecordState(LocalId, 8, 1000, 2, 0, CarFrame.Create(light));
        var report = new C2S_CollisionReport
        {
            PlayerId = OtherId, OtherId = LocalId, Generation = 1, OtherGeneration = 2,
            Tick = 10, OtherTick = 8, ServerTimeMs = 1000, LocalDominant = true
        };
        var reporter = new CollisionLedger();
        reporter.Record(ref report);
        gm.Submit(report, OtherId, 1020);
        var replies = gm.Expire(1250);
        Assert.IsFalse(reporter.ShouldApply(replies.Single(r => r.PlayerId == OtherId), 1260));
        var correction = replies.Single(r => r.PlayerId == LocalId);
        var recipient = new CollisionLedger();
        var mode = new CorrectionGamemode(stage) { SuppressRemoteSimulation = true };
        AttachPair(mode, heavy, light, false);
        ((ContO)heavy).Z += 8000;
        var damage = 0;
        mode.BeforeCollisionPass = () =>
        {
            Assert.IsTrue(recipient.TryApply(mode, light, heavy, correction, 1280));
            damage = light.CarPhysics.DamagePoints;
            Assert.IsFalse(recipient.TryApply(mode, light, heavy, correction, 1281));
            Assert.AreEqual(damage, light.CarPhysics.DamagePoints);
        };
        Tick(mode.Physics, 2);
        Assert.AreEqual(0, light.CarPhysics.DamagePoints);
        mode.Physics.GameTick();
        Assert.IsTrue(damage > 0);
        Assert.AreEqual(heavy.CarPhysics.Im, light.CarPhysics.LastDamageFrom);
    }

    [TestMethod]
    public void ApplyCollisionCorrection_OutsideScheduledPass_IsRefused()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: true);
        var gamemode = new CorrectionGamemode(stage);
        var (local, remote) = AttachPair(gamemode, heavy, light, heavyIsLocal: true);
        gamemode.SuppressRemoteSimulation = true;
        var localFrame = CarFrame.Create(local);
        var remoteFrame = CarFrame.Create(remote);
        var before = Snapshot(local);

        Assert.IsFalse(
            gamemode.ApplyCollisionCorrection(local, remote, localFrame, remoteFrame, localDominant: true),
            "corrections only land inside the scheduled-pass drain"
        );
        Assert.AreEqual(before.Damage, local.CarPhysics.DamagePoints);
        CollectionAssert.AreEqual(before.Scz, Snapshot(local).Scz);
    }

    [TestMethod]
    public void ApplyCollisionCorrection_SuppressionOffOrCollisionsDisabled_NeverDrains()
    {
        var stage = CreateStage();
        var (heavy, light) = OverlappingPair(heavyIsClient: true);
        var gamemode = new CorrectionGamemode(stage);
        var (local, remote) = AttachPair(gamemode, heavy, light, heavyIsLocal: true);
        ((ContO)local).Z += 8000;
        ((ContO)remote).Z -= 8000;
        var localFrame = CarFrame.Create(local);
        var remoteFrame = CarFrame.Create(remote);
        var drains = 0;
        gamemode.BeforeCollisionPass = () =>
        {
            drains++;
            gamemode.ApplyCollisionCorrection(local, remote, localFrame, remoteFrame, localDominant: true);
        };

        // Suppression off: the drain point is not invoked on the pass.
        Tick(gamemode.Physics, 3);
        Assert.AreEqual(0, drains, "BeforeCollisionPass requires suppression");

        gamemode.SuppressRemoteSimulation = true;
        gamemode.Physics.CarCollisionsEnabled = false;
        var damage = local.CarPhysics.DamagePoints;
        Tick(gamemode.Physics, 3);
        Assert.AreEqual(0, drains, "no scheduled pass runs while collisions are disabled");
        Assert.AreEqual(damage, local.CarPhysics.DamagePoints);
    }
}
