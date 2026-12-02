using NFMWorldLibrary.Content;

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
}
