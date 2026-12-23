using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Library.Test;

[TestClass]
public class InventoryNoticeTests
{
    private static InventoryResponse Inventory(int points, params (int Id, bool New)[] items) => new(
        [.. items.Select(i => new CosmeticItem(i.Id, "Item " + i.Id, CosmeticKind.Pattern, "Stars", [], false, ItemRarity.Rare))],
        points,
        false,
        "",
        [.. items.Select(i => new OwnedItemInfo(i.Id, "Race drop", i.New))]
    );

    private static string[] Titles(InventoryResponse? before, InventoryResponse after)
        => [.. InventoryRewards.Between(before, after).Select(notice => notice.Title)];

    [TestMethod]
    public void AnnouncesOnlyWhatWasNotThereBefore()
    {
        // Item 1 is still marked new, but was already announced.
        CollectionAssert.AreEqual(
            new[] { "New item: Item 3" },
            Titles(Inventory(0, (1, true), (2, false)), Inventory(0, (1, true), (2, false), (3, true)))
        );
    }

    [TestMethod]
    public void BoughtItemsAndSpentPointsAreSilent()
        => Assert.IsEmpty(Titles(Inventory(600), Inventory(0, (1, false))));

    [TestMethod]
    public void ManyItems_OrAFirstLookOnThisDevice_AreSummarised()
    {
        var many = Inventory(0, (1, true), (2, true), (3, true), (4, true));
        CollectionAssert.AreEqual(new[] { "New items" }, Titles(Inventory(0), many));
        CollectionAssert.AreEqual(new[] { "New items" }, Titles(null, Inventory(50, (1, true), (2, false))));
        Assert.IsEmpty(Titles(null, Inventory(50, (2, false))));
    }

    [TestMethod]
    public void DuplicateDrops_AnnounceTheirPoints()
        => CollectionAssert.AreEqual(new[] { "Duplicate drop" }, Titles(Inventory(10), Inventory(35)));
}
