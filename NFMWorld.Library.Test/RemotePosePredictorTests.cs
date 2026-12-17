using NFMWorldLibrary;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

[TestClass]
public class RemotePosePredictorTests
{
    private static RemotePose Pose(double x, double yaw = 0)
        => new((fix64)x, (fix64)0, (fix64)0, (fix64)yaw, (fix64)0, (fix64)0);

    private static RemotePoseSnapshot Snap(RemotePose pose, double remoteMs, double localMs)
        => new(pose, TimeSpan.FromMilliseconds(remoteMs), TimeSpan.FromMilliseconds(localMs));

    private static (RemotePose Pose, RemotePoseSampleKind Kind) Sample(RemotePosePredictor predictor, double localMs)
    {
        Assert.IsTrue(predictor.TrySample(TimeSpan.FromMilliseconds(localMs), out var pose, out var kind));

        return (pose, kind);
    }

    private static void AssertNear(double expected, fix64 actual, string what)
        => Assert.AreEqual(expected, (double)actual, 0.001, what);

    [TestMethod]
    public void NoSnapshotsCannotSample()
    {
        var predictor = new RemotePosePredictor();
        Assert.IsFalse(predictor.HasPose);
        Assert.AreEqual(0, predictor.BufferedSnapshots);
        Assert.IsFalse(predictor.TrySample(TimeSpan.Zero, out _, out _));
    }

    [TestMethod]
    public void ParameterlessAndDefaultStructOptionsCarryRealDefaults()
    {
        var implicitPredictor = new RemotePosePredictor();
        Assert.AreEqual(TimeSpan.Zero, implicitPredictor.InterpolationDelay);
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), implicitPredictor.MaxExtrapolation);

        var defaultStructPredictor = new RemotePosePredictor(new RemotePosePredictorOptions());
        Assert.AreEqual(TimeSpan.Zero, defaultStructPredictor.InterpolationDelay);
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), defaultStructPredictor.MaxExtrapolation);

        var defaults = RemotePosePredictorOptions.Default;
        Assert.AreEqual(10000, (double)defaults.MaxSpeed, 0.001, "max speed world units per second");
        Assert.AreEqual(1080, (double)defaults.MaxAngularSpeedDegreesPerSecond, 0.001, "max angular speed degrees per second");
        Assert.AreEqual(5000, (double)defaults.CorrectionDecaySpeed, 0.001, "correction decay world units per second");
        Assert.AreEqual(
            720,
            (double)defaults.CorrectionAngleDecayDegreesPerSecond,
            0.001,
            "correction angle decay degrees per second"
        );
        Assert.AreEqual(50, (double)defaults.SnapSlackDistance, 0.001, "snap slack world units");
        Assert.AreEqual(15, (double)defaults.SnapAngleSlackDegrees, 0.001, "snap angle slack degrees");
    }

    [TestMethod]
    public void SingleSnapshotIsHeldWithoutVelocity()
    {
        var predictor = new RemotePosePredictor();
        Assert.AreEqual(RemotePosePushResult.Accepted, predictor.Push(Snap(Pose(7000), 5000, 0)));
        var atArrival = Sample(predictor, 0);
        AssertNear(7000, atArrival.Pose.X, "x at arrival");
        Assert.AreEqual(RemotePoseSampleKind.Held, Sample(predictor, 10000).Kind);
        AssertNear(7000, Sample(predictor, 10000).Pose.X, "x held later");
    }

    [TestMethod]
    public void InterpolationWorksWithUnsynchronizedSenderClock()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0), 5000, 0));
        predictor.Push(Snap(Pose(6000, 90), 6000, 1000));
        var midpoint = Sample(predictor, 500);
        Assert.AreEqual(RemotePoseSampleKind.Interpolated, midpoint.Kind);
        AssertNear(3000, midpoint.Pose.X, "x midpoint");
        AssertNear(45, midpoint.Pose.Xz, "yaw midpoint");
    }

    [TestMethod]
    public void AngleInterpolationTakesShortestArcAcrossWrap()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0, 170), 0, 0));
        predictor.Push(Snap(Pose(0, -170), 1000, 1000));
        var midpoint = Sample(predictor, 500);
        AssertNear(180, fix64.Abs(midpoint.Pose.Xz), "yaw wraps through 180");
        AssertNear(-170, Sample(predictor, 1000).Pose.Xz, "yaw at end");
        Assert.AreEqual(170, (double)RemotePose.WrapAngleDegrees((fix64)170), 0.001);
        Assert.AreEqual(-170, (double)RemotePose.WrapAngleDegrees((fix64)190), 0.001);
        Assert.AreEqual(170, (double)RemotePose.WrapAngleDegrees((fix64)(-190)), 0.001);
        Assert.AreEqual(0, (double)RemotePose.WrapAngleDegrees((fix64)360), 0.001);
    }

    [TestMethod]
    public void ExtrapolationIsCappedAtDefaultHundredMilliseconds()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        var soon = Sample(predictor, 1050);
        Assert.AreEqual(RemotePoseSampleKind.Extrapolated, soon.Kind);
        AssertNear(6300, soon.Pose.X, "x briefly extrapolated");
        var late = Sample(predictor, 6000);
        Assert.AreEqual(RemotePoseSampleKind.ExtrapolationCapped, late.Kind);
        AssertNear(6600, late.Pose.X, "x held at extrapolation cap");
    }

    [TestMethod]
    public void CaptureAgeAdvancesMotionAtArrival()
    {
        var predictor = new RemotePosePredictor();
        var age = TimeSpan.FromMilliseconds(80);
        predictor.Push(new RemotePoseSnapshot(Pose(0), TimeSpan.Zero, age, age));
        predictor.Push(
            new RemotePoseSnapshot(
                Pose(6000),
                TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(1080),
                age
            )
        );

        var atArrival = Sample(predictor, 1080);
        Assert.AreEqual(RemotePoseSampleKind.Extrapolated, atArrival.Kind);
        AssertNear(6480, atArrival.Pose.X, "estimated capture age is predicted");
    }

    [TestMethod]
    [DataRow(30)]
    [DataRow(80)]
    [DataRow(160)]
    public void DelayedSnapshotsPredictFromCaptureTime(int latencyMs)
    {
        var predictor = new RemotePosePredictor();
        var age = TimeSpan.FromMilliseconds(latencyMs);
        predictor.Push(new RemotePoseSnapshot(Pose(0), TimeSpan.FromSeconds(7), age, age));
        predictor.Push(
            new RemotePoseSnapshot(
                Pose(600),
                TimeSpan.FromMilliseconds(7100),
                TimeSpan.FromMilliseconds(100 + latencyMs),
                age
            )
        );

        var sample = Sample(predictor, 100 + latencyMs);
        AssertNear(600 + 6 * Math.Min(latencyMs, 100), sample.Pose.X, "bounded latency prediction");
        Assert.AreEqual(latencyMs > 100 ? RemotePoseSampleKind.ExtrapolationCapped
            : RemotePoseSampleKind.Extrapolated, sample.Kind);
    }

    [TestMethod]
    public void NegativeAgeDoesNotPredictFromTheFuture()
    {
        var predictor = new RemotePosePredictor();
        var age = TimeSpan.FromMilliseconds(-40);
        predictor.Push(new RemotePoseSnapshot(Pose(0), TimeSpan.Zero, TimeSpan.Zero, age));
        predictor.Push(
            new RemotePoseSnapshot(
                Pose(600),
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromMilliseconds(100),
                age
            )
        );

        AssertNear(600, Sample(predictor, 100).Pose.X, "negative age is treated as zero");
    }

    [TestMethod]
    public void DuplicateAndOutOfOrderSnapshotsAreDropped()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        Assert.AreEqual(RemotePosePushResult.DuplicateOrOutOfOrder, predictor.Push(Snap(Pose(3000), 500, 1100)));
        Assert.AreEqual(RemotePosePushResult.DuplicateOrOutOfOrder, predictor.Push(Snap(Pose(99000), 1000, 1200)));
        Assert.AreEqual(2, predictor.BufferedSnapshots);
        AssertNear(3000, Sample(predictor, 500).Pose.X, "x unaffected by dropped snapshots");
    }

    [TestMethod]
    public void TeleportSnapsInsteadOfGliding()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        Assert.AreEqual(RemotePosePushResult.Snapped, predictor.Push(Snap(Pose(66000), 2000, 2000)));
        var snapped = Sample(predictor, 2000);
        Assert.AreEqual(RemotePoseSampleKind.Snapped, snapped.Kind);
        AssertNear(66000, snapped.Pose.X, "x jumps to teleported pose");
        Assert.AreNotEqual(RemotePoseSampleKind.Snapped, Sample(predictor, 2100).Kind);
    }

    [TestMethod]
    public void LargeTeleportDoesNotOverflowDistanceCheck()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0), 0, 0));
        Assert.AreEqual(RemotePosePushResult.Snapped, predictor.Push(Snap(Pose(65536), 16, 16)));
        AssertNear(65536, Sample(predictor, 16).Pose.X, "teleport reaches its destination");
    }

    [TestMethod]
    public void AngleJumpAndLongRemoteGapSnap()
    {
        var byAngle = new RemotePosePredictor();
        byAngle.Push(Snap(Pose(0, 0), 0, 0));
        Assert.AreEqual(RemotePosePushResult.Snapped, byAngle.Push(Snap(Pose(0, 90), 16, 16)));

        var byGap = new RemotePosePredictor();
        byGap.Push(Snap(Pose(0), 0, 0));
        Assert.AreEqual(RemotePosePushResult.Snapped, byGap.Push(Snap(Pose(12000), 2000, 2000)));
    }

    [TestMethod]
    public void BatchedTicksAndDroppedPacketsKeepSimulationVelocityAcrossWrap()
    {
        var predictor = new RemotePosePredictor();
        var time = TimeSpan.Zero;
        var arrival = TimeSpan.FromMilliseconds(30);
        predictor.Push(new RemotePoseSnapshot(Pose(0), time, arrival));
        time += RemotePoseSnapshot.SimulationInterval(0, uint.MaxValue);
        Assert.AreEqual(
            RemotePosePushResult.Accepted,
            predictor.Push(new RemotePoseSnapshot(Pose(100), time, arrival))
        );
        time += RemotePoseSnapshot.SimulationInterval(3, 0);
        Assert.AreEqual(
            RemotePosePushResult.Accepted,
            predictor.Push(new RemotePoseSnapshot(Pose(400), time, arrival + time))
        );
        Assert.AreEqual(500d, (double)Sample(predictor, 30 + 5000d / 63).Pose.X, 0.1);
    }

    [TestMethod]
    public void FullSpeedPerTickMovementDoesNotSnap()
    {
        var predictor = new RemotePosePredictor();
        var i = 0;

        while (i != 8)
        {
            Assert.AreEqual(RemotePosePushResult.Accepted, predictor.Push(Snap(Pose(i * 100, i * 10), i * 16, i * 16)));
            i++;
        }

        var midpoint = Sample(predictor, 56);
        AssertNear(350, midpoint.Pose.X, "midpoint of full-speed segment");
        AssertNear(35, midpoint.Pose.Xz, "yaw midpoint of fast spin");
    }

    [TestMethod]
    public void StreamResetKeepsCaptureAgeForPrediction()
    {
        var predictor = new RemotePosePredictor();
        var age = TimeSpan.FromMilliseconds(80);
        predictor.SnapTo(new RemotePoseSnapshot(Pose(0), TimeSpan.Zero, age, age));
        predictor.Push(
            new RemotePoseSnapshot(
                Pose(600),
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromMilliseconds(180),
                age
            )
        );

        AssertNear(1080, Sample(predictor, 180).Pose.X, "new stream predicts from capture time");
    }

    [TestMethod]
    public void SnapToClearsVelocityAndResetClearsEverything()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        predictor.SnapTo(Snap(Pose(50000), 5000, 5000));
        Assert.AreEqual(1, predictor.BufferedSnapshots);
        var afterSnap = Sample(predictor, 6000);
        Assert.AreEqual(RemotePoseSampleKind.Snapped, afterSnap.Kind);
        AssertNear(50000, afterSnap.Pose.X, "snapped pose held without old velocity");
        predictor.Reset();
        Assert.IsFalse(predictor.HasPose);
        Assert.AreEqual(0, predictor.BufferedSnapshots);
        Assert.IsFalse(predictor.TrySample(TimeSpan.FromMilliseconds(6000), out _, out _));
    }

    [TestMethod]
    public void BufferIsBoundedAndKeepsNewestSnapshots()
    {
        var options = RemotePosePredictorOptions.Default;
        options.MaxSnapshots = 4;
        var predictor = new RemotePosePredictor(options);
        var i = 0;

        while (i != 10)
        {
            predictor.Push(Snap(Pose(i * 600), i * 100, i * 100));
            i++;
        }

        Assert.AreEqual(4, predictor.BufferedSnapshots);
        AssertNear(5400, Sample(predictor, 900).Pose.X, "newest snapshot retained");
    }

    [TestMethod]
    public void ClockOffsetCorrectionPerPushIsBounded()
    {
        var options = RemotePosePredictorOptions.Default;
        options.MaxClockOffsetCorrectionPerPush = TimeSpan.FromMilliseconds(50);
        var predictor = new RemotePosePredictor(options);
        predictor.Push(Snap(Pose(0), 5000, 0));
        predictor.Push(Snap(Pose(6000), 6000, 900));
        AssertNear(3000, Sample(predictor, 475).Pose.X, "midpoint uses bounded mapped time 950ms");
        AssertNear(6000, Sample(predictor, 950).Pose.X, "second snapshot mapped at 950ms not 900ms");
    }

    [TestMethod]
    public void OrdinaryCorrectionsGlideThenConverge()
    {
        var options = RemotePosePredictorOptions.Default;
        options.MaxExtrapolation = TimeSpan.FromSeconds(2);
        options.CorrectionDecaySpeed = (fix64)2000;
        var predictor = new RemotePosePredictor(options);
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        AssertNear(9000, Sample(predictor, 1500).Pose.X, "extrapolated before correction arrives");
        predictor.Push(Snap(Pose(14000), 2000, 2000));
        AssertNear(9000, Sample(predictor, 1500).Pose.X, "displayed pose does not jump when ideal changes");
        AssertNear(11500, Sample(predictor, 1750).Pose.X, "correction decays at bounded rate");
        AssertNear(14000, Sample(predictor, 2000).Pose.X, "correction fully converged");
    }

    [TestMethod]
    public void SmallPositionAndWrapCorrectionsEaseInWithoutSlowingSteadyTravel()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(0, 179), 0, 0));
        predictor.Push(Snap(Pose(96, 179), 16, 16));
        AssertNear(480, Sample(predictor, 80).Pose.X, "steady motion");

        predictor.Push(Snap(Pose(212, -177), 32, 32));
        predictor.Push(Snap(Pose(308, -177), 48, 48));
        var adjusted = Sample(predictor, 96).Pose;
        Assert.IsTrue(adjusted.X > 576 && adjusted.X < 586, $"first step {adjusted.X}");
        var yawStep = RemotePose.WrapAngleDegrees(adjusted.Xz - 179);
        Assert.IsTrue(yawStep > 0 && yawStep < 2, $"first turn {yawStep}");

        for (var t = 112; t <= 320; t += 16)
        {
            predictor.Push(
                new RemotePoseSnapshot(
                    Pose((t - 48) * 6 + 20, -177),
                    TimeSpan.FromMilliseconds(t - 48),
                    TimeSpan.FromMilliseconds(t),
                    TimeSpan.FromMilliseconds(48)
                )
            );
            adjusted = Sample(predictor, t).Pose;
        }

        Assert.AreEqual(1940, (double)adjusted.X, 0.5);
        Assert.AreEqual(-177, (double)adjusted.Xz, 0.1);
    }

    [TestMethod]
    public void LateStreamTracksFullSpeedAtTheHorizonThenHoldsDuringLoss()
    {
        var predictor = new RemotePosePredictor();

        for (var i = 0; i < 32; i++)
        {
            var capture = TimeSpan.FromMilliseconds(i * 16);
            var age = TimeSpan.FromMilliseconds(160);
            predictor.Push(new RemotePoseSnapshot(Pose(i * 112), capture, capture + age, age));

            if (i == 0)
                continue;

            var point = Sample(predictor, i * 16 + 160);
            Assert.AreEqual(RemotePoseSampleKind.ExtrapolationCapped, point.Kind);
            Assert.AreEqual(i * 112 + 700, (double)point.Pose.X, 0.01, $"step {i}");
        }

        Assert.AreEqual(31 * 112 + 700, (double)Sample(predictor, 900).Pose.X, 0.01);
    }

    [TestMethod]
    public void LiveWheelsKeepMovingAcrossHorizonButStopDuringOutage()
    {
        var predictor = new RemotePosePredictor();
        var frame = new CarFrame();
        for (var i = 0; i < 4; i++)
            frame.WheelVelocities.Scx[i] = 250;

        var age = TimeSpan.FromMilliseconds(95);
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, TimeSpan.Zero, age, age));
        frame.CarPosition.X = (fix64)85.6;
        var dt = TimeSpan.FromMilliseconds(16);
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, dt, dt + age, age));

        var before = Sample(predictor, 111);
        var after = Sample(predictor, 127);
        AssertNear(85.6, after.Pose.X - before.Pose.X, "one full step despite a missing snapshot");
        var capped = Sample(predictor, 225);
        Assert.AreEqual(RemotePoseSampleKind.ExtrapolationCapped, capped.Kind);
        Assert.AreEqual(capped.Pose.X, Sample(predictor, 500).Pose.X);
    }

    [TestMethod]
    public void ContactUsesTheLatestAlignedWheelsWithoutWaitingForVisualCorrection()
    {
        var predictor = new RemotePosePredictor();
        var frame = new CarFrame();
        var step = TimeSpan.FromSeconds(1d / Physics.TargetTps);
        var age = step * 5;
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, TimeSpan.Zero, age, age));
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, step, age + step, age));
        Assert.IsTrue(predictor.TrySample(age + step, out _, out _));

        for (var i = 0; i < 4; i++)
            frame.WheelVelocities.Scz[i] = 4;
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, step * 2, age + step * 2, age));
        Assert.IsTrue(predictor.TrySample(age + step * 2, out var shown, out _));
        var contact = predictor.ContactPose(shown);
        AssertNear(60 * Physics.PHYSICS_MULTIPLIER, contact.Z, "integrated wheels over five ticks");
        Assert.IsTrue(shown.Z > 0 && shown.Z < contact.Z);
    }

    [TestMethod]
    public void BrakingFrameDoesNotProjectPreImpactTravelIntoTheNextCar()
    {
        var predictor = new RemotePosePredictor();
        var frame = new CarFrame();
        var age = TimeSpan.FromMilliseconds(80);
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, TimeSpan.Zero, age, age));
        frame.CarPosition.Z = 100;
        var dt = TimeSpan.FromMilliseconds(16);
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, dt, dt + age, age));
        AssertNear(100, Sample(predictor, 96).Pose.Z, "stopped wheels");

        for (var i = 0; i < 4; i++)
            frame.WheelVelocities.Scz[i] = -100;
        predictor.Push(RemotePoseSnapshot.FromCarFrame(frame, dt * 2, dt * 2 + age, age));
        var next = Sample(predictor, 112).Pose;
        Assert.IsTrue(next.Z < 100 && next.Z > -72, $"bounded rebound {next.Z}");
    }

    [TestMethod]
    public void ExtrapolationVelocityIsClamped()
    {
        var options = RemotePosePredictorOptions.Default;
        options.SnapSlackDistance = (fix64)50000;
        options.MaxSpeed = (fix64)1000;
        var predictor = new RemotePosePredictor(options);
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        AssertNear(6100, Sample(predictor, 1100).Pose.X, "velocity clamped to one thousand units per second");
    }

    [TestMethod]
    public void InterpolationDelayOverrideForSpectators()
    {
        var options = RemotePosePredictorOptions.Default;
        options.InterpolationDelay = TimeSpan.FromMilliseconds(200);
        var predictor = new RemotePosePredictor(options);
        predictor.Push(Snap(Pose(0), 0, 0));
        predictor.Push(Snap(Pose(6000), 1000, 1000));
        AssertNear(5400, Sample(predictor, 1100).Pose.X, "render time trails local time by delay");
        AssertNear(6000, Sample(predictor, 1200).Pose.X, "render time reaches newest snapshot");
        predictor.InterpolationDelay = TimeSpan.Zero;
        var extrapolated = Sample(predictor, 1300);
        Assert.AreEqual(RemotePoseSampleKind.ExtrapolationCapped, extrapolated.Kind);
        AssertNear(6600, extrapolated.Pose.X, "zero delay extrapolates again");
    }

    [TestMethod]
    public void SamplingBeforeFirstSnapshotHoldsIt()
    {
        var predictor = new RemotePosePredictor();
        predictor.Push(Snap(Pose(3000), 1000, 1000));
        var early = Sample(predictor, 0);
        Assert.AreEqual(RemotePoseSampleKind.Held, early.Kind);
        AssertNear(3000, early.Pose.X, "first pose held before its mapped time");
    }

    [TestMethod]
    public void PoseRoundTripsThroughCarFrameFieldsOnly()
    {
        var pose = new RemotePose((fix64)1000, (fix64)250, (fix64)(-760), (fix64)(-170), (fix64)4, (fix64)5);
        var frame = new CarFrame();
        frame.Speed = (fix64)282;
        pose.ApplyTo(ref frame);
        AssertNear(1000, frame.CarPosition.X, "frame x");
        AssertNear(250, frame.CarPosition.Y, "frame y");
        AssertNear(-760, frame.CarPosition.Z, "frame z");
        AssertNear(-170, frame.CarRotation.Xz, "frame yaw");
        AssertNear(4, frame.CarRotation.Pxy, "frame pxy");
        AssertNear(5, frame.CarRotation.Pzy, "frame pzy");
        AssertNear(282, frame.Speed, "non-pose frame field untouched");
        var roundTripped = RemotePose.FromCarFrame(frame);
        AssertNear(1000, roundTripped.X, "roundtrip x");
        AssertNear(-170, roundTripped.Xz, "roundtrip yaw");
    }
}
