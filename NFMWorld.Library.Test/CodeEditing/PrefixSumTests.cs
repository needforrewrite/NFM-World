using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class PrefixSumTests
{
    [TestMethod]
    public void PrefixAndFind()
    {
        var sums = new PrefixSum([1, 0, 3, 2, 0, 1]);
        Assert.AreEqual(7L, sums.Total);
        Assert.AreEqual(4L, sums.Prefix(3));
        Assert.AreEqual((0, 0), sums.Find(0));
        Assert.AreEqual((2, 0), sums.Find(1));
        Assert.AreEqual((2, 2), sums.Find(3));
        Assert.AreEqual((3, 0), sums.Find(4));
        Assert.AreEqual((5, 0), sums.Find(6));
        Assert.AreEqual((5, 0), sums.Find(100));
        sums.Set(1, 2);
        Assert.AreEqual((1, 0), sums.Find(1));
        Assert.AreEqual(9L, sums.Total);
        sums.Splice(0, 2, [5]);
        Assert.AreEqual(11L, sums.Total);
        Assert.AreEqual((1, 0), sums.Find(5));
    }
}
