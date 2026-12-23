using NFMWorld.UI;

namespace NFMWorld.Library.Test;

[TestClass]
public class PasteOrderTests
{
    [TestMethod]
    public void RangeIncludesBothTreesAndPreservesEarlierSelections()
    {
        HashSet<int> selected = [12, 38];
        HierarchyOrder.AddRange([37, 38, 39, 40, 41, 42, 43, 44, 45, 46], selected, 38, 45);
        Assert.IsTrue(selected.SetEquals([12, 38, 39, 40, 41, 42, 43, 44, 45]));
    }

    [TestMethod]
    public void ReverseRangeUsesVisibleOrderAndSkipsHiddenAnchors()
    {
        HashSet<int> selected = [45];
        HierarchyOrder.AddRange([37, 38, 158, 40, 45, 46], selected, 45, 38);
        Assert.IsTrue(selected.SetEquals([38, 158, 40, 45]));
        HierarchyOrder.AddRange([37, 46], selected, 38, 46);
        Assert.IsTrue(selected.SetEquals([38, 158, 40, 45, 46]));
    }

    [TestMethod]
    public void PasteFollowsSourceInManualOrder()
    {
        int[] order = [32, 31, 119, 156, 157, 158, 33, 34];
        Assert.AreEqual(6, HierarchyOrder.AfterSources(order, new HashSet<int> { 158 }));
        Assert.AreEqual(1, HierarchyOrder.AfterSources(order, new HashSet<int> { 32 }));
        Assert.AreEqual(5, HierarchyOrder.AfterSources(order, new HashSet<int> { 157, 31 }));
        Assert.AreEqual(order.Length, HierarchyOrder.AfterSources(order, new HashSet<int> { 999 }));
        Assert.AreEqual(order.Length, HierarchyOrder.AfterSources(order, new HashSet<int>()));
    }
}
