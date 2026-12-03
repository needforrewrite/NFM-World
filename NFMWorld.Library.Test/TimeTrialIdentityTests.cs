using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class TimeTrialIdentityTests
{
    private static readonly string ArchiveHash = new('a', 64);

    [TestMethod]
    public void ArchiveReferenceUsesTheStoredHashWithoutRepackaging()
    {
        var packaged = false;
        var hash = TimeTrialIdentity.Resolve(
            "archive/" + ArchiveHash,
            () =>
            {
                packaged = true;

                return [1, 2, 3];
            }
        );

        Assert.AreEqual(ArchiveHash, hash);
        Assert.IsFalse(packaged, "repackaging an archive stage changes the hash the replay pins");
    }

    [TestMethod]
    public void LocalStockReferenceHashesItsCanonicalPackage()
    {
        var hash = TimeTrialIdentity.Resolve("nfm2/1_introductory", () => "canonical"u8.ToArray());

        Assert.AreEqual(ContentHashes.Of("canonical"u8), hash);
    }

    [TestMethod]
    public void UnpublishedLocalReferenceWithoutAPackageHasNoIdentity()
    {
        Assert.IsNull(TimeTrialIdentity.Resolve("user/my-stage", null));
    }

    [TestMethod]
    [DataRow("tiki", 3529, "tiki", 3529, true)]
    [DataRow("tiki", 3529, "TIKI", 3529, true)]
    [DataRow("tiki", 3529, "other", 3529, false)]
    [DataRow("tiki", 3529, "tiki", 3530, false)]
    [DataRow(null, 3529, "tiki", 3529, false)]
    [DataRow("tiki", 0, "tiki", 0, false)]
    public void OwnBestUpload_IsRecognisedByAccountAndTime(
        string? account,
        int localTicks,
        string username,
        int ticks,
        bool expected
    )
        => Assert.AreEqual(expected, TimeTrialIdentity.IsOwnBestUpload(account, localTicks, username, ticks));

    [TestMethod]
    public void StockCarIdentityIgnoresAppearanceButKeepsWheelFitment()
    {
        const string id = "nfmm/radicalone";
        var stock = StockCatalog.Find(AppContext.BaseDirectory, AssetKind.Car, id)!;
        var original = ((RadpackRad3d)RadpackSerializer.Deserialize(stock.Bytes)).Rad;
        var painted = CarPaint.CreateInstance(
            original,
            [new Color3(255, 190, 0), new Color3(20, 40, 100)],
            new WheelAppearance { OriginalWheels = true, RimColor = new Color3(3, 5, 7) }
        );

        Assert.AreNotEqual(stock.Hash, TimeTrialIdentity.ResolveCar(id, painted, null));
        Assert.AreEqual(stock.Hash, TimeTrialIdentity.ResolveCar(id, painted, stock));

        painted.Wheels[0] = painted.Wheels[0] with { Width = painted.Wheels[0].Width * 2 };
        var modifiedHash = TimeTrialIdentity.ResolveCar(id, painted, null);
        Assert.AreNotEqual(stock.Hash, modifiedHash);
        Assert.AreEqual(modifiedHash, TimeTrialIdentity.ResolveCar(id, painted, stock));
    }
}
