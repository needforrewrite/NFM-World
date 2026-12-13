using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

/// <summary>
/// The GM corroborates lag-prediction collision reports against the frames it relays. These
/// tests drive that arbiter directly: pairing, expiry into a correction, replay/reorder
/// handling, and the ownership, stream, reset and proximity validation around them.
/// </summary>
[TestClass]
public class CollisionReconciliationTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid BotA = Guid.NewGuid();

    private const ulong GenA = 11;
    private const ulong GenB = 22;
    private const ulong ResetA = 2;
    private const ulong ResetB = 3;
    private const long TimeBase = 100_000;
    private const long TickMs = 16;

    private static long TimeAt(uint tick) => TimeBase + tick * TickMs;

    private static CarFrame Frame(double x, double speed, double power = 1)
    {
        var frame = new CarFrame();
        frame.CarPosition = ((fix64)x, (fix64)0, (fix64)0);
        frame.Speed = (fix64)speed;
        frame.Power = (fix64)power;

        return frame;
    }

    private static CollisionReconciler Create()
    {
        var reconciler = new CollisionReconciler();
        reconciler.RegisterPlayer(A, A, moment: 1);
        reconciler.RegisterPlayer(B, B, moment: 1);
        reconciler.RegisterPlayer(BotA, A, moment: 1);

        return reconciler;
    }

    private static void Seed(
        CollisionReconciler reconciler,
        Guid player,
        ulong generation,
        ulong reset,
        double xAtTick0,
        double dxPerTick,
        double speed,
        bool reversed = false
    )
    {
        var ticks = Enumerable.Range(0, 21).Select(t => (uint)t).ToArray();

        if (reversed)
            ticks = ticks.Reverse().ToArray();

        foreach (var tick in ticks)
        {
            var frame = Frame(xAtTick0 + tick * dxPerTick, speed);
            reconciler.RecordState(player, tick, TimeAt(tick), generation, reset, frame);

            // A duplicated relay must not displace the first copy.
            reconciler.RecordState(player, tick, TimeAt(tick), generation, reset, frame);
        }
    }

    private static C2S_CollisionReport ReportA(
        ulong sequence,
        uint tick,
        uint otherTick,
        long serverTimeMs,
        bool localDominant = true
    )
        => new()
        {
            PlayerId = A,
            OtherId = B,
            Sequence = sequence,
            ServerTimeMs = serverTimeMs,
            Tick = tick,
            OtherTick = otherTick,
            Generation = GenA,
            OtherGeneration = GenB,
            Reset = ResetA,
            OtherReset = ResetB,
            LocalDominant = localDominant
        };

    private static C2S_CollisionReport ReportB(
        ulong sequence,
        uint tick,
        uint otherTick,
        long serverTimeMs,
        bool localDominant = false
    )
        => new()
        {
            PlayerId = B,
            OtherId = A,
            Sequence = sequence,
            ServerTimeMs = serverTimeMs,
            Tick = tick,
            OtherTick = otherTick,
            Generation = GenB,
            OtherGeneration = GenA,
            Reset = ResetB,
            OtherReset = ResetA,
            LocalDominant = localDominant
        };

    [TestMethod]
    public void PairedReports_ConfirmBothOwnersWithTheirOwnSequenceTimeAndStreams()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, xAtTick0: 0, dxPerTick: 8, speed: 200);
        Seed(reconciler, B, GenB, ResetB, xAtTick0: 100, dxPerTick: 8, speed: 100);

        var first = ReportA(sequence: 1, tick: 10, otherTick: 9, serverTimeMs: TimeAt(10));
        var waiting = reconciler.Submit(first, A, nowMs: TimeAt(10) + 50);

        Assert.AreEqual(0, waiting.Count);
        Assert.AreEqual(1, reconciler.PendingCount);

        var second = ReportB(sequence: 7, tick: 10, otherTick: 10, serverTimeMs: TimeAt(10) + 10);
        var resolutions = reconciler.Submit(second, B, nowMs: TimeAt(10) + 60);

        Assert.AreEqual(0, reconciler.PendingCount);
        Assert.AreEqual(2, resolutions.Count);

        var toA = resolutions.Single(r => r.PlayerId == A);
        var toB = resolutions.Single(r => r.PlayerId == B);

        Assert.AreNotEqual(0UL, toA.EncounterId);
        Assert.AreEqual(toA.EncounterId, toB.EncounterId);

        // Each confirmation consumes that owner's own ledger entry, so it echoes their
        // sequence, stream/reset view and report time, with the same impact in owner order.
        Assert.AreEqual(1UL, toA.MatchedSequence);
        Assert.AreEqual(TimeAt(10), toA.ServerTimeMs);
        Assert.AreEqual(GenA, toA.Generation);
        Assert.AreEqual(GenB, toA.OtherGeneration);
        Assert.AreEqual(ResetA, toA.Reset);
        Assert.AreEqual(ResetB, toA.OtherReset);
        Assert.IsTrue(toA.LocalDominant);
        Assert.IsTrue(toA.HasImpactFrames && toB.HasImpactFrames);
        Assert.AreEqual((fix64)80, toA.LocalFrame.CarPosition.X);
        Assert.AreEqual((fix64)180, toA.OtherFrame.CarPosition.X);
        Assert.AreEqual(toA.LocalFrame.CarPosition.X, toB.OtherFrame.CarPosition.X);
        Assert.AreEqual(toA.OtherFrame.CarPosition.X, toB.LocalFrame.CarPosition.X);

        Assert.AreEqual(7UL, toB.MatchedSequence);
        Assert.AreEqual(TimeAt(10) + 10, toB.ServerTimeMs);
        Assert.AreEqual(GenB, toB.Generation);
        Assert.AreEqual(GenA, toB.OtherGeneration);
        Assert.IsFalse(toB.LocalDominant);

        Assert.AreEqual(0, reconciler.Expire(TimeAt(10) + 10_000).Count);
    }

    [TestMethod]
    public void UnmatchedReport_ExpiresToReporterConfirmationAndCorrectionAtReporterTick()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, xAtTick0: 0, dxPerTick: 8, speed: 300);
        // B's snapshots arrive reordered; its tick-10 frame is still the aligned one.
        Seed(reconciler, B, GenB, ResetB, xAtTick0: 400, dxPerTick: 10, speed: 100, reversed: true);

        var report = ReportA(sequence: 3, tick: 10, otherTick: 8, serverTimeMs: TimeAt(10));
        var submitted = reconciler.Submit(report, A, nowMs: TimeAt(10) + 40);

        Assert.AreEqual(0, submitted.Count);
        Assert.AreEqual(0, reconciler.Expire(TimeAt(10) + 40 + CollisionReconciler.BufferMs).Count);

        var resolutions = reconciler.Expire(TimeAt(10) + 41 + CollisionReconciler.BufferMs);

        Assert.AreEqual(2, resolutions.Count);
        var confirmation = resolutions.Single(r => r.MatchedSequence != 0);
        var correction = resolutions.Single(r => r.MatchedSequence == 0);

        Assert.AreEqual(A, confirmation.PlayerId);
        Assert.AreEqual(3UL, confirmation.MatchedSequence);
        Assert.AreEqual(confirmation.EncounterId, correction.EncounterId);
        Assert.AreNotEqual(0UL, correction.EncounterId);

        Assert.AreEqual(B, correction.PlayerId);
        Assert.AreEqual(A, correction.OtherId);
        Assert.AreEqual(TimeAt(10), correction.ServerTimeMs);
        Assert.AreEqual(GenB, correction.Generation);
        Assert.AreEqual(GenA, correction.OtherGeneration);
        Assert.AreEqual(ResetB, correction.Reset);
        Assert.AreEqual(ResetA, correction.OtherReset);
        Assert.IsFalse(correction.LocalDominant, "A's faster frame makes A dominant, not B");

        // Aligned at the reporter's tick 10, not at the stale tick 8 the reporter drove on:
        // B tick 10 x=500 (tick 8 would be 480), A tick 10 x=80.
        Assert.AreEqual((fix64)500, correction.LocalFrame.CarPosition.X);
        Assert.AreEqual((fix64)80, correction.OtherFrame.CarPosition.X);
    }

    [TestMethod]
    public void Pairing_PrefersClosestReportAndIsOneToOne()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, 0, 8, speed: 200);
        Seed(reconciler, B, GenB, ResetB, 100, 8, speed: 100);

        reconciler.Submit(ReportA(1, tick: 10, otherTick: 9, TimeAt(10)), A, TimeAt(10) + 50);
        reconciler.Submit(ReportA(2, tick: 13, otherTick: 11, TimeAt(10) + 40), A, TimeAt(10) + 52);
        Assert.AreEqual(2, reconciler.PendingCount);

        var resolutions =
            reconciler.Submit(ReportB(9, tick: 10, otherTick: 10, TimeAt(10) + 2), B, TimeAt(10) + 60);

        Assert.AreEqual(2, resolutions.Count);
        Assert.AreEqual(
            1UL,
            resolutions.Single(r => r.PlayerId == A).MatchedSequence,
            "the counterpart 2 ms away wins over the one 38 ms away"
        );
        Assert.AreEqual(1, reconciler.PendingCount, "the second A report is left unmatched");

        var expired = reconciler.Expire(TimeAt(10) + 60 + CollisionReconciler.BufferMs + 1);

        Assert.AreEqual(2UL, expired.Single(r => r.PlayerId == A).MatchedSequence);
        Assert.AreNotEqual(resolutions[0].EncounterId, expired[0].EncounterId);
    }

    [TestMethod]
    public void Duplicate_AndReplayedSequences_AreRejected_ReorderIsTolerated()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, 0, 8, speed: 200);
        Seed(reconciler, B, GenB, ResetB, 100, 8, speed: 100);

        reconciler.Submit(ReportA(5, tick: 10, otherTick: 9, TimeAt(10)), A, TimeAt(10) + 50);
        Assert.AreEqual(1, reconciler.PendingCount);

        reconciler.Submit(ReportA(5, tick: 10, otherTick: 9, TimeAt(10)), A, TimeAt(10) + 51);
        Assert.AreEqual(1, reconciler.PendingCount, "exact duplicate");

        // A never-seen sequence one step behind is a reorder, not a replay.
        reconciler.Submit(ReportA(4, tick: 13, otherTick: 10, TimeAt(13)), A, TimeAt(13) + 50);
        Assert.AreEqual(2, reconciler.PendingCount, "reordered sequence");

        reconciler.Submit(ReportA(2000, tick: 16, otherTick: 14, TimeAt(16)), A, TimeAt(16) + 50);
        Assert.AreEqual(3, reconciler.PendingCount);

        reconciler.Submit(ReportA(1, tick: 19, otherTick: 18, TimeAt(19)), A, TimeAt(19) + 50);
        reconciler.Submit(ReportA(900, tick: 19, otherTick: 18, TimeAt(19)), A, TimeAt(19) + 50);
        Assert.AreEqual(3, reconciler.PendingCount, "sequences replayed from before the window");
    }

    [TestMethod]
    public void Validation_RejectsFarApartCars_WrongStreams_AndStaleOtherTick()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, 0, 8, speed: 200);
        Seed(reconciler, B, GenB, ResetB, 100, 8, speed: 100);

        var wrongGeneration = ReportA(1, 10, 9, TimeAt(10));
        wrongGeneration.Generation = 999;
        reconciler.Submit(wrongGeneration, A, TimeAt(10) + 50);

        var wrongReset = ReportA(1, 10, 9, TimeAt(10));
        wrongReset.Reset = 999;
        reconciler.Submit(wrongReset, A, TimeAt(10) + 50);

        var wrongOtherGeneration = ReportA(1, 10, 9, TimeAt(10));
        wrongOtherGeneration.OtherGeneration = 999;
        reconciler.Submit(wrongOtherGeneration, A, TimeAt(10) + 50);

        var staleOtherTick = ReportA(1, 10, otherTick: unchecked(10u - 2000u), TimeAt(10));
        reconciler.Submit(staleOtherTick, A, TimeAt(10) + 50);

        var wrongSender = ReportA(1, 10, 9, TimeAt(10));
        reconciler.Submit(wrongSender, B, TimeAt(10) + 50);

        Assert.AreEqual(0, reconciler.PendingCount);

        // Rejections do not burn the sequence: the same report, fixed, is accepted.
        reconciler.Submit(ReportA(1, 10, 9, TimeAt(10)), A, TimeAt(10) + 60);
        Assert.AreEqual(1, reconciler.PendingCount);

        var far = Create();
        Seed(far, A, GenA, ResetA, 0, 8, speed: 200);
        Seed(far, B, GenB, ResetB, xAtTick0: 10_000, dxPerTick: 8, speed: 100);
        far.Submit(ReportA(1, 10, 9, TimeAt(10)), A, TimeAt(10) + 50);

        Assert.AreEqual(0, far.PendingCount);
        Assert.AreEqual(0, far.Expire(TimeAt(10) + 10_000).Count);
    }

    [TestMethod]
    public void SameOwnerPairs_AreRejected_BotVersusStrangerIsAllowed()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, 0, 8, speed: 200);
        Seed(reconciler, B, GenB, ResetB, 100, 8, speed: 100);
        Seed(reconciler, BotA, GenA, ResetA, 50, 8, speed: 200);

        var sameOwner = new C2S_CollisionReport
        {
            PlayerId = A,
            OtherId = BotA,
            Sequence = 1,
            ServerTimeMs = TimeAt(10),
            Tick = 10,
            OtherTick = 10,
            Generation = GenA,
            OtherGeneration = GenA,
            Reset = ResetA,
            OtherReset = ResetA
        };
        reconciler.Submit(sameOwner, A, TimeAt(10) + 50);
        Assert.AreEqual(0, reconciler.PendingCount, "both cars are simulated by A");

        var botReport = new C2S_CollisionReport
        {
            PlayerId = BotA,
            OtherId = B,
            Sequence = 2,
            ServerTimeMs = TimeAt(10),
            Tick = 10,
            OtherTick = 9,
            Generation = GenA,
            OtherGeneration = GenB,
            Reset = ResetA,
            OtherReset = ResetB,
            LocalDominant = true
        };
        reconciler.Submit(botReport, A, TimeAt(10) + 50);
        Assert.AreEqual(1, reconciler.PendingCount, "A may report for the bot it simulates");
    }

    [TestMethod]
    public void DominantDirection_IsDecidedFromFrames_NotTheReportersWord()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, 0, 8, speed: 100);
        Seed(reconciler, B, GenB, ResetB, 100, 8, speed: 300);

        // A claims A dominant; B claims B dominant. B's frame is the faster one.
        reconciler.Submit(ReportA(1, 10, 9, TimeAt(10), localDominant: true), A, TimeAt(10) + 50);
        var resolutions =
            reconciler.Submit(ReportB(4, 10, 10, TimeAt(10) + 4, localDominant: true), B, TimeAt(10) + 60);

        Assert.AreEqual(2, resolutions.Count);
        Assert.IsFalse(resolutions.Single(r => r.PlayerId == A).LocalDominant);
        Assert.IsTrue(resolutions.Single(r => r.PlayerId == B).LocalDominant);

        // Unmatched: the correction to B must also carry the frame-decided direction.
        var lone = Create();
        Seed(lone, A, GenA, ResetA, 0, 8, speed: 100);
        Seed(lone, B, GenB, ResetB, 100, 8, speed: 300);
        lone.Submit(ReportA(1, 10, 9, TimeAt(10), localDominant: true), A, TimeAt(10) + 50);

        var expired = lone.Expire(TimeAt(10) + 50 + CollisionReconciler.BufferMs + 1);
        var correction = expired.Single(r => r.PlayerId == B);

        Assert.AreEqual(0UL, correction.MatchedSequence);
        Assert.IsTrue(correction.LocalDominant, "B is dominant however A reported it");
    }

    [TestMethod]
    public void DepartedOtherSide_GetsNoCorrection_ReporterStillConfirmed()
    {
        var reconciler = Create();
        Seed(reconciler, A, GenA, ResetA, 0, 8, speed: 200);
        Seed(reconciler, B, GenB, ResetB, 100, 8, speed: 100);

        reconciler.Submit(ReportA(1, 10, 9, TimeAt(10)), A, TimeAt(10) + 50);
        reconciler.MarkDeparted(B);

        var resolutions = reconciler.Expire(TimeAt(10) + 50 + CollisionReconciler.BufferMs + 1);

        Assert.AreEqual(1, resolutions.Count);
        Assert.AreEqual(A, resolutions[0].PlayerId);
        Assert.AreEqual(1UL, resolutions[0].MatchedSequence);
    }

    [TestMethod]
    public void FreshSequenceCannotRepeatContactOrBypassCollisionCadence()
    {
        var gm = Create();
        Seed(gm, A, GenA, ResetA, 0, 8, 200);
        Seed(gm, B, GenB, ResetB, 100, 8, 100);
        for (uint tick = 10; tick <= 13; ++tick)
            gm.Submit(ReportA(tick, tick, tick, TimeAt(tick)), A, TimeAt(tick) + 20);
        gm.Submit(ReportA(99, 10, 10, TimeAt(10)), A, TimeAt(13) + 25);
        var results = gm.Expire(TimeAt(13) + 240);
        CollectionAssert.AreEquivalent(
            new ulong[] { 10, 13 },
            results.Where(r => r.PlayerId == A).Select(r => r.MatchedSequence).ToArray()
        );
        Assert.AreEqual(2, results.Count(r => r.PlayerId == B && r.MatchedSequence == 0));
    }

    [TestMethod]
    public void LateCounterpartCannotCreateASecondCorrection()
    {
        var gm = Create();
        Seed(gm, A, GenA, ResetA, 0, 8, 200);
        Seed(gm, B, GenB, ResetB, 100, 8, 100);
        var time = TimeAt(10);
        gm.Submit(ReportA(1, 10, 9, time), A, time + 10);
        Assert.AreEqual(2, gm.Expire(time + 200).Count);
        gm.Submit(ReportB(1, 10, 9, time), B, time + 260);
        Assert.AreEqual(0, gm.Expire(time + 500).Count);
    }

    [TestMethod]
    public void ResetDuringWindowDiscardsHistoricalCorrection()
    {
        var gm = Create();
        Seed(gm, A, GenA, ResetA, 0, 8, 200);
        Seed(gm, B, GenB, ResetB, 100, 8, 100);
        var time = TimeAt(20);
        gm.Submit(ReportA(1, 20, 19, time), A, time + 10);
        gm.RecordState(B, 21, time + 16, GenB, ResetB + 1, Frame(0, 0));
        gm.RecordState(B, 20, time, GenB, ResetB, Frame(100, 100));
        Assert.IsFalse(gm.Expire(time + 250).Any(r => r.MatchedSequence == 0));
    }

    [TestMethod]
    public void CollisionPackets_RoundTrip()
    {
        var report = ReportA(12, tick: 34, otherTick: 33, serverTimeMs: TimeAt(34));
        var reportBack = (C2S_CollisionReport)MultiplayerUtils.TryDeserializeC2SPacket(
            22,
            TightPackSerializer.Serialize(report)
        )!;

        Assert.AreEqual(report.PlayerId, reportBack.PlayerId);
        Assert.AreEqual(report.OtherId, reportBack.OtherId);
        Assert.AreEqual(report.Sequence, reportBack.Sequence);
        Assert.AreEqual(report.ServerTimeMs, reportBack.ServerTimeMs);
        Assert.AreEqual(report.Tick, reportBack.Tick);
        Assert.AreEqual(report.OtherTick, reportBack.OtherTick);
        Assert.AreEqual(report.Generation, reportBack.Generation);
        Assert.AreEqual(report.OtherGeneration, reportBack.OtherGeneration);
        Assert.AreEqual(report.Reset, reportBack.Reset);
        Assert.AreEqual(report.OtherReset, reportBack.OtherReset);
        Assert.AreEqual(report.LocalDominant, reportBack.LocalDominant);

        var resolution = new S2C_CollisionResolution
        {
            EncounterId = 99,
            PlayerId = B,
            OtherId = A,
            Generation = GenB,
            OtherGeneration = GenA,
            Reset = ResetB,
            OtherReset = ResetA,
            ServerTimeMs = TimeAt(10),
            MatchedSequence = 0,
            LocalFrame = Frame(500, 100),
            OtherFrame = Frame(80, 300),
            LocalDominant = false
        };
        var resolutionBack = (S2C_CollisionResolution)MultiplayerUtils.TryDeserializeS2CPacket(
            -25,
            TightPackSerializer.Serialize(resolution)
        )!;

        Assert.AreEqual(resolution.EncounterId, resolutionBack.EncounterId);
        Assert.AreEqual(resolution.PlayerId, resolutionBack.PlayerId);
        Assert.AreEqual(resolution.MatchedSequence, resolutionBack.MatchedSequence);
        Assert.AreEqual((fix64)500, resolutionBack.LocalFrame.CarPosition.X);
        Assert.AreEqual((fix64)80, resolutionBack.OtherFrame.CarPosition.X);
        Assert.AreEqual(resolution.LocalDominant, resolutionBack.LocalDominant);
    }
}
