using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Library.Test.Anticheat;

[TestClass]
public class AnticheatRuntimeTests
{
    [TestMethod]
    [DataRow(false, true, null, false)]
    [DataRow(false, true, "", false)]
    [DataRow(false, true, "disabled", true)]
    [DataRow(false, false, null, true)]
    [DataRow(true, true, null, true)]
    public void MayStartServer_OfficialServerWithoutModule_FailsClosed(
        bool available,
        bool official,
        string? setting,
        bool expected
    )
        => Assert.AreEqual(expected, AnticheatRuntime.MayStartServer(available, official, setting));

    [TestMethod]
    public void Verify_OtherPurposeOrBuild_IsRefused()
    {
        var guard = new FakeGuard();
        byte[] message = [1, 2, 3];
        var proof = guard.Prove(ProofPurpose.Handshake, message);

        Assert.IsTrue(guard.Verify(guard.BuildId, ProofPurpose.Handshake, message, proof));
        Assert.IsFalse(guard.Verify(guard.BuildId, ProofPurpose.Heartbeat, message, proof));
        Assert.IsFalse(guard.Verify("other", ProofPurpose.Handshake, message, proof));
        Assert.IsFalse(new FakeGuard(seed: 2).Verify(guard.BuildId, ProofPurpose.Handshake, message, proof));
    }

    [TestMethod]
    public void IsBlocking_ReportOnlyFlags_AreNot()
    {
        Assert.IsFalse(
            (GuardFlags.UnknownModule | GuardFlags.SyntheticInput | GuardFlags.KernelDriver | GuardFlags.VirtualMachine)
                .IsBlocking()
        );
        Assert.IsTrue((GuardFlags.UnknownModule | GuardFlags.Timing).IsBlocking());
    }

    [TestMethod]
    public void MatchHwid_SameFingerprint_Matches()
    {
        var guard = new FakeGuard();

        Assert.IsTrue(guard.MatchHwid(guard.Hwid, guard.Hwid));
        Assert.IsFalse(guard.MatchHwid(guard.Hwid, ""));
        Assert.IsFalse(guard.MatchHwid("", guard.Hwid));
        Assert.IsFalse(guard.MatchHwid(guard.Hwid, "BBBB"));
    }
}
