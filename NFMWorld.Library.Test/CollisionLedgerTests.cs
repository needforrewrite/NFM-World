using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class CollisionLedgerTests
{
    private static readonly Guid Driver = new(1, 0, 0, new byte[8]);
    private static readonly Guid Opponent = new(2, 0, 0, new byte[8]);

    private static C2S_CollisionReport Report(long time) => new()
    {
        PlayerId = Driver, OtherId = Opponent, ServerTimeMs = time,
        Tick = 123, OtherTick = 98, Generation = 7, OtherGeneration = 9, Reset = 2, OtherReset = 1
    };

    private static S2C_CollisionResolution Resolve(ulong id, long time, ulong match = 0) => new()
    {
        PlayerId = Driver, OtherId = Opponent, ServerTimeMs = time, MatchedSequence = match,
        Generation = 7, OtherGeneration = 9, Reset = 2, OtherReset = 1, EncounterId = id
    };

    [TestMethod]
    public void ReorderedConfirmationsDoNotConsumeAdjacentMissingHit()
    {
        var ledger = new CollisionLedger();
        var first = Report(1000);
        var third = Report(1095);
        ledger.Record(ref first);
        ledger.Record(ref third);
        Assert.IsFalse(ledger.ShouldApply(Resolve(3, 1095, third.Sequence), 1300));
        Assert.IsFalse(ledger.ShouldApply(Resolve(1, 1000, first.Sequence), 1300));
        Assert.IsTrue(ledger.ShouldApply(Resolve(2, 1048), 1300));
        Assert.IsFalse(ledger.ShouldApply(Resolve(2, 1048), 1420));
        Assert.IsFalse(ledger.ShouldApply(Resolve(2, 1048), 2800));
    }

    [TestMethod]
    public void LostReportSuppressesOnlyOneCorrectionEvenWhenDeliveryRepeats()
    {
        var ledger = new CollisionLedger();
        var hit = Report(1000);
        ledger.Record(ref hit);
        Assert.IsFalse(ledger.ShouldApply(Resolve(1, 1001), 1200));
        Assert.IsFalse(ledger.ShouldApply(Resolve(1, 1001), 1201));
        Assert.IsTrue(ledger.ShouldApply(Resolve(2, 1048), 1300));
        Assert.IsFalse(ledger.ShouldApply(Resolve(3, 1000, hit.Sequence), 1400));
    }

    [TestMethod]
    public void BotsResetsAndReconnectsCannotConsumeAnotherCarsPrediction()
    {
        var ledger = new CollisionLedger();
        var hit = Report(2000);
        ledger.Record(ref hit);
        Assert.IsTrue(ledger.ShouldApply(Resolve(1, 2000) with { PlayerId = Guid.Empty }, 2200));
        Assert.IsTrue(ledger.ShouldApply(Resolve(2, 2000) with { OtherGeneration = 10 }, 2200));
        Assert.IsTrue(ledger.ShouldApply(Resolve(3, 2000) with { Reset = 3 }, 2200));
        Assert.IsFalse(ledger.ShouldApply(Resolve(4, 1952), 2200));
    }

    [TestMethod]
    public void OpcodeDispatchPreservesFrameReferencesAndHistoricalVelocities()
    {
        var report = Report(1000);
        new CollisionLedger().Record(ref report);
        var decoded = (C2S_CollisionReport)MultiplayerUtils.TryDeserializeC2SPacket(22, TightPackSerializer.Serialize(report))!;
        Assert.AreEqual(report, decoded);
        var result = Resolve(7, 1000);
        result.LocalFrame.WheelVelocities.Scz[3] = 270;
        result.OtherFrame.CarPosition.X = -900;
        result.LocalDominant = true;
        var reply = (S2C_CollisionResolution)MultiplayerUtils.TryDeserializeS2CPacket(
            -25,
            TightPackSerializer
                .Serialize(result)
        )!;
        Assert.AreEqual(result.EncounterId, reply.EncounterId);
        Assert.AreEqual(result.LocalFrame.WheelVelocities.Scz[3], reply.LocalFrame.WheelVelocities.Scz[3]);
        Assert.AreEqual(result.OtherFrame.CarPosition.X, reply.OtherFrame.CarPosition.X);
        Assert.IsTrue(reply.LocalDominant);
    }
}
