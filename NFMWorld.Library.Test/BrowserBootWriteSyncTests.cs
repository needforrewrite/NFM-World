using NFMWorld.Platform;

namespace NFMWorld.Library.Test;

/// <summary>
/// The browser write root is mirrored to IndexedDB by draining changes out of it; these pin the
/// restore/drain delta logic that mirror depends on.
/// </summary>
[TestClass]
public class BrowserBootWriteSyncTests
{
    private string _root = null!;
    private Dictionary<string, (long Length, long MtimeTicks)> _persisted = null!;

    [TestInitialize]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "nfmw-browserboot", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _persisted = [];
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private (List<(string Path, byte[] Bytes)> Written, List<string> Deleted) Drain()
        => BrowserBoot.DrainWriteDelta(_root, _persisted);

    [TestMethod]
    public void Restore_ThenDrain_ReportsNothingNew()
    {
        BrowserBoot.RestoreWriteFile(_root, _persisted, "data/cfg/settings.cfg", [1, 2, 3]);

        var (written, deleted) = Drain();

        Assert.AreEqual(0, written.Count);
        Assert.AreEqual(0, deleted.Count);
        CollectionAssert.AreEqual(
            new byte[] { 1, 2, 3 },
            File.ReadAllBytes(Path.Combine(_root, "data", "cfg", "settings.cfg"))
        );
    }

    [TestMethod]
    public void NewModifyDelete_AreReportedOnceEach()
    {
        var file = Path.Combine(_root, "data", "cfg", "car-colors.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [9]);

        var first = Drain();
        Assert.AreEqual(1, first.Written.Count);
        Assert.AreEqual("data/cfg/car-colors.json", first.Written[0].Path);
        CollectionAssert.AreEqual(new byte[] { 9 }, first.Written[0].Bytes);
        Assert.AreEqual(0, first.Deleted.Count);

        Assert.AreEqual(0, Drain().Written.Count);

        File.WriteAllBytes(file, [9, 8, 7]);
        var changed = Drain();
        Assert.AreEqual(1, changed.Written.Count);
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, changed.Written[0].Bytes);

        File.Delete(file);
        var deleted = Drain();
        Assert.AreEqual(0, deleted.Written.Count);
        CollectionAssert.AreEqual(new[] { "data/cfg/car-colors.json" }, deleted.Deleted);
    }

    [TestMethod]
    public void AtomicTempFiles_AreNotSynced()
    {
        File.WriteAllBytes(Path.Combine(_root, "settings.cfg.tmp-deadbeef"), [1]);
        File.WriteAllBytes(Path.Combine(_root, "archive-0123.abcdef.tmp"), [2]);

        Assert.AreEqual(0, Drain().Written.Count);
    }

    [TestMethod]
    public void UnacknowledgedWrite_IsRetriedWithoutBeingReportedTwice()
    {
        var inFlight = new Dictionary<string, (long Length, long MtimeTicks)>();
        var deletes = new HashSet<string>();
        var file = Path.Combine(_root, "data", "cfg", "settings.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [4]);

        var first = BrowserBoot.DrainWriteDelta(_root, _persisted, inFlight, deletes);
        Assert.AreEqual(1, first.Written.Count);
        Assert.AreEqual(0, _persisted.Count);

        var whileInFlight = BrowserBoot.DrainWriteDelta(_root, _persisted, inFlight, deletes);
        Assert.AreEqual(0, whileInFlight.Written.Count);

        inFlight.Clear();
        var retry = BrowserBoot.DrainWriteDelta(_root, _persisted, inFlight, deletes);
        Assert.AreEqual(1, retry.Written.Count);
    }

    [TestMethod]
    public void Restore_EscapingPaths_AreRefused()
    {
        BrowserBoot.RestoreWriteFile(_root, _persisted, "../evil.txt", [1]);
        BrowserBoot.RestoreWriteFile(_root, _persisted, "data/../../evil.txt", [1]);

        Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(_root)!, "evil.txt")));
        Assert.AreEqual(0, Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Count());
    }
}
