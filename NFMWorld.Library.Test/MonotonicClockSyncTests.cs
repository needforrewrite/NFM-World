using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class MonotonicClockSyncTests
{
    [TestMethod]
    public void SymmetricExchange_RecoversOffsetAndRttExactly()
    {
        var est = new ClockOffsetEstimator();
        Assert.IsTrue(est.AddSample(1000, 6050, 6050, 1100));
        Assert.AreEqual(5000L, est.OffsetMilliseconds);
        Assert.AreEqual(100L, est.EstimatedRttMilliseconds);
    }

    [TestMethod]
    public void AsymmetricDelay_ErrorIsBoundedByHalfTheRtt()
    {
        var est = new ClockOffsetEstimator();
        // Forward leg 80ms, return leg 20ms, true offset 5000ms: estimate is off by (80-20)/2.
        Assert.IsTrue(est.AddSample(1000, 6080, 6080, 1100));
        Assert.AreEqual(5030L, est.OffsetMilliseconds);
        Assert.IsTrue(Math.Abs(est.OffsetMilliseconds - 5000) * 2 <= 100);
    }

    [TestMethod]
    public void QueuedSample_DoesNotReplaceTheCleanEstimate()
    {
        var est = new ClockOffsetEstimator();
        Assert.IsTrue(est.AddSample(1000, 6010, 6010, 1020));
        Assert.IsTrue(est.AddSample(2000, 7400, 7400, 2500));
        Assert.AreEqual(5000L, est.OffsetMilliseconds);
        Assert.AreEqual(20L, est.EstimatedRttMilliseconds);
        Assert.IsTrue(est.AddSample(3000, 8007, 8007, 3010));
        Assert.AreEqual(5002L, est.OffsetMilliseconds);
        Assert.AreEqual(10L, est.EstimatedRttMilliseconds);
    }

    [TestMethod]
    public void MalformedSamples_AreRejected()
    {
        var est = new ClockOffsetEstimator();
        Assert.IsFalse(est.AddSample(1000, 1050, 1050, 999));
        Assert.IsFalse(est.AddSample(1000, 1050, 1040, 1100));
        Assert.IsFalse(est.AddSample(1000, 1010, 1200, 1100));
        Assert.IsFalse(est.HasEstimate);
    }

    [TestMethod]
    public void StaleSamples_ExpireFromTheWindow()
    {
        var est = new ClockOffsetEstimator();
        Assert.IsTrue(est.AddSample(900, 950, 950, 1000));
        Assert.IsTrue(est.AddSample(31900, 38950, 38950, 32000));
        Assert.AreEqual(1, est.SampleCount);
        Assert.AreEqual(7000L, est.OffsetMilliseconds);
    }

    [TestMethod]
    public void AgeEstimate_ClampsAndNeedsAnEstimate()
    {
        var est = new ClockOffsetEstimator();
        Assert.IsFalse(est.TryEstimateAgeMilliseconds(2000, 6750, out _));
        Assert.IsTrue(est.AddSample(1000, 6050, 6050, 1100));
        Assert.IsTrue(est.TryEstimateAgeMilliseconds(2000, 6750, out var age));
        Assert.AreEqual(250L, age);
        Assert.IsTrue(est.TryEstimateAgeMilliseconds(2000, 99999, out age));
        Assert.AreEqual(0L, age);
    }

    [TestMethod]
    public void SynchronizedPeersPredictForwardAcrossBothNetworkLegs()
    {
        var sender = new ClockOffsetEstimator();
        var receiver = new ClockOffsetEstimator();
        Assert.IsTrue(sender.AddSample(1000, 6050, 6050, 1100));
        Assert.IsTrue(receiver.AddSample(1000, 3050, 3050, 1100));

        var predictor = new RemotePosePredictor();

        for (var i = 0; i < 2; i++)
        {
            long capture = 2000 + i * 100;
            long arrival = 5080 + i * 100;
            Assert.IsTrue(
                receiver.TryEstimateAgeMilliseconds(
                    arrival,
                    capture + sender.OffsetMilliseconds,
                    out var age
                )
            );
            Assert.AreEqual(80L, age);
            var pose = new RemotePose((FixedMathSharp.Fixed64)(i * 600), default, default, default, default, default);
            predictor.Push(
                new RemotePoseSnapshot(
                    pose,
                    TimeSpan.FromMilliseconds(capture),
                    TimeSpan.FromMilliseconds(arrival),
                    TimeSpan.FromMilliseconds(age)
                )
            );
        }

        Assert.IsTrue(predictor.TrySample(TimeSpan.FromMilliseconds(5180), out var predicted, out _));
        Assert.AreEqual(1080d, (double)predicted.X, 0.01);
    }

    [TestMethod]
    public void TickSequence_IsWrapSafeAndAcceptsTickZeroAfterWrap()
    {
        Assert.IsFalse(TickSequence.IsAfter(0, 0));
        Assert.IsTrue(TickSequence.IsAfter(0, uint.MaxValue));
        Assert.IsFalse(TickSequence.IsAfter(uint.MaxValue, 0));
        Assert.AreEqual(8, TickSequence.SignedDelta(5, uint.MaxValue - 2));
    }

    [TestMethod]
    public void WastedTracker_WrapsAndResetsOnNewGeneration()
    {
        var tracker = new RaceWastedTracker();
        var player = Guid.NewGuid();
        Assert.IsTrue(tracker.TryUpdate(player, uint.MaxValue - 1, false, out _));
        Assert.IsTrue(tracker.TryUpdate(player, 0, true, out var died));
        Assert.IsTrue(died);
        Assert.IsFalse(tracker.TryUpdate(player, 0, true, out _));
        Assert.IsTrue(tracker.TryUpdate(player, 100, false, 1, out _));
        Assert.IsTrue(tracker.TryUpdate(player, 0, true, 2, out died));
        Assert.IsTrue(died);
        Assert.IsFalse(tracker.TryUpdate(player, 0, true, 2, out _));
    }

    [TestMethod]
    public void Metadata_ClampsUntrustedMonotonicValues()
    {
        var meta = new SnapshotReceiveMetadata(long.MaxValue, null, 1, 2, 3, -5);
        Assert.AreEqual(MonotonicBounds.MaxSafeMilliseconds, meta.SenderMonotonicMs);
        Assert.AreEqual(0L, meta.ServerRelayMonotonicMs);
        Assert.IsFalse(meta.EstimatedAge.HasValue);
    }

    [TestMethod]
    public void ClockSyncPackets_RoundTripThroughOpcodeDispatch()
    {
        var req = new C2S_ClockSyncRequest { ClientMonotonicMs = 123456, Sequence = 9 };
        var reqBack = (C2S_ClockSyncRequest)MultiplayerUtils.TryDeserializeC2SPacket(21, TightPackSerializer.Serialize(req))!;
        Assert.AreEqual(123456L, reqBack.ClientMonotonicMs);
        Assert.AreEqual(9u, reqBack.Sequence);
        var resp = new S2C_ClockSyncResponse
        {
            Sequence = 9, ClientMonotonicMs = 123456, ServerReceiveMonotonicMs = 123500, ServerSendMonotonicMs = 123501
        };
        var respBack = (S2C_ClockSyncResponse)MultiplayerUtils.TryDeserializeS2CPacket(-24, TightPackSerializer.Serialize(resp))!;
        Assert.AreEqual(123500L, respBack.ServerReceiveMonotonicMs);
        Assert.AreEqual(123501L, respBack.ServerSendMonotonicMs);
    }

    [TestMethod]
    public void PlayerStatePackets_CarryTimingFieldsThroughOpcodeDispatch()
    {
        var state = new PlayerState { CarFrame = default, Ticks = 42, CurrentTime = DateTimeOffset.UnixEpoch };
        var c2s = new C2S_PlayerState
        {
            State = state, PlayerId = Guid.Empty, SenderCaptureMonotonicMs = 777, SenderCaptureServerTimeMs = 888,
            SenderStreamGeneration = 55
        };
        var c2sBack = (C2S_PlayerState)MultiplayerUtils.TryDeserializeC2SPacket(7, TightPackSerializer.Serialize(c2s))!;
        Assert.AreEqual(777L, c2sBack.SenderCaptureMonotonicMs);
        Assert.AreEqual(888L, c2sBack.SenderCaptureServerTimeMs);
        Assert.AreEqual(55UL, c2sBack.SenderStreamGeneration);
        var s2c = new S2C_PlayerState
        {
            PlayerId = Guid.NewGuid(), State = state, SenderCaptureMonotonicMs = 777, SenderCaptureServerTimeMs = 888,
            SenderStreamGeneration = 55, StreamGeneration = 3, ServerRelayMonotonicMs = 889
        };
        var s2cBack = (S2C_PlayerState)MultiplayerUtils.TryDeserializeS2CPacket(-3, TightPackSerializer.Serialize(s2c))!;
        Assert.AreEqual(777L, s2cBack.SenderCaptureMonotonicMs);
        Assert.AreEqual(3UL, s2cBack.StreamGeneration);
        Assert.AreEqual(889L, s2cBack.ServerRelayMonotonicMs);
    }
}
