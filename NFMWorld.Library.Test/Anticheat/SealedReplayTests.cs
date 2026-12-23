using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test.Anticheat;

[TestClass]
public class SealedReplayTests
{
    private IAnticheat _original = null!;

    [TestInitialize]
    public void Setup()
    {
        _original = AnticheatRuntime.Client;
        TheVFS.VFS.MountWriteDestination(Path.Combine(Path.GetTempPath(), "nfmw-sealed", Guid.NewGuid().ToString("N")));
    }

    [TestCleanup]
    public void Restore() => AnticheatRuntime.Client = _original;

    private static SavedTimeTrial Recording()
        => new("test/car", "test/stage", new StageLoader(), new Rad3d([], castsShadow: false, fileName: "test/car"))
        {
            RunId = "run", RunSeed = -3
        };

    [TestMethod]
    public void Save_OnAnOfficialBuild_OnlyOpensThere()
    {
        AnticheatRuntime.Client = new FakeGuard();
        Recording().Save();
        var loaded = SavedTimeTrial.Load("test/car", "test/stage");
        Assert.AreEqual("run", loaded?.RunId);
        Assert.AreEqual(-3, loaded?.RunSeed);

        AnticheatRuntime.Client = new UnavailableAnticheat();
        Assert.IsNull(SavedTimeTrial.Load("test/car", "test/stage"));

        Recording().Save();
        AnticheatRuntime.Client = new FakeGuard();
        Assert.IsNotNull(SavedTimeTrial.Load("test/car", "test/stage"), "a plain recording opens everywhere");
    }

    // The replay key outlives the build key, or every update would lock players out of their recordings.
    [TestMethod]
    public void Load_AfterAnUpdate_StillOpens()
    {
        AnticheatRuntime.Client = new FakeGuard("v1", seed: 1);
        var file = SavedTimeTrial.Protect(Recording().ToBytes());
        AnticheatRuntime.Client = new FakeGuard("v2", seed: 2);
        Assert.IsNotNull(SavedTimeTrial.Load(file));
    }

    [TestMethod]
    public void Protect_SameRunTwice_DiffersOnDiskButNotInDigest()
    {
        AnticheatRuntime.Client = new FakeGuard();
        var plain = Recording().ToBytes();
        byte[] first = SavedTimeTrial.Protect(plain), second = SavedTimeTrial.Protect(plain);
        CollectionAssert.AreNotEqual(first, second);
        Assert.AreEqual(SavedTimeTrial.Load(first)!.Digest(), SavedTimeTrial.Load(second)!.Digest());

        first[^1] ^= 1;
        Assert.IsNull(SavedTimeTrial.Load(first));
    }

    [TestMethod]
    public void Apply_SameSeed_ChangesEveryStatTheSameTinyAmount()
    {
        var stock = CarStats.Default;
        var varied = StatVariation.Apply(stock, 42);
        Assert.AreEqual(varied, StatVariation.Apply(stock, 42));
        Assert.AreNotEqual(varied, StatVariation.Apply(stock, 43));
        Assert.AreEqual(1.0, (double)varied.Grip / (double)stock.Grip, 1.01e-4);
        Assert.AreEqual(stock.Maxmag, varied.Maxmag);
    }
}
