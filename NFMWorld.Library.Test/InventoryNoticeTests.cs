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
            new[] { "You got 1 new item!" },
            Titles(Inventory(0, (1, true), (2, false)), Inventory(0, (1, true), (2, false), (3, true)))
        );
    }

    [TestMethod]
    public void TwoGrantsProduceOneToastEvenWithAnOlderPendingItem()
        => CollectionAssert.AreEqual(
            new[] { "You got 2 new items!" },
            Titles(Inventory(0, (1, true)), Inventory(0, (1, true), (2, true), (3, true)))
        );

    [TestMethod]
    public void BoughtItemsAndSpentPointsAreSilent()
        => Assert.IsEmpty(Titles(Inventory(600), Inventory(0, (1, false))));

    [TestMethod]
    public void ManyItems_OrAFirstLookOnThisDevice_AreSummarised()
    {
        var many = Inventory(0, (1, true), (2, true), (3, true), (4, true));
        CollectionAssert.AreEqual(new[] { "You got 4 new items!" }, Titles(Inventory(0), many));
        CollectionAssert.AreEqual(new[] { "You got 1 new item!" }, Titles(null, Inventory(50, (1, true), (2, false))));
        Assert.IsEmpty(Titles(null, Inventory(50, (2, false))));
    }

    [TestMethod]
    public void AchievementToastOnlyShowsCount()
    {
        var after = Inventory(0, (1, true)) with
        {
            Owned = [new OwnedItemInfo(1, "Scrapper (Cars wasted: 50)", true, new AchievementInfo("Scrapper", "Cars wasted: 50"))]
        };

        var notice = InventoryRewards.Between(Inventory(0), after).Single();
        Assert.IsTrue(notice.IsNew);
        Assert.AreEqual("You got 1 new item!", notice.Title);
        Assert.AreEqual("", notice.Message);
        Assert.IsNull(InventoryRewards.Between(Inventory(10), Inventory(35)).Single().Unlocked);
    }

    [TestMethod]
    public void DuplicateDrops_AnnounceTheirPoints()
        => CollectionAssert.AreEqual(new[] { "Duplicate drop" }, Titles(Inventory(10), Inventory(35)));

    [TestMethod]
    public void DuplicateDrops_NameTheItem_OnlyWhenItExplainsThePoints()
    {
        var item = new CosmeticItem(7, "Item 7", CosmeticKind.Pattern, "Stars", [], false, ItemRarity.Uncommon);
        InventoryResponse After(int points) => Inventory(points) with { LastDuplicate = new DuplicateDrop(item, 25) };

        var notice = InventoryRewards.Between(Inventory(10), After(35)).Single();
        Assert.AreEqual("Duplicate drop: Item 7", notice.Title);
        Assert.AreEqual(item, notice.Item);
        Assert.IsFalse(notice.IsNew);

        CollectionAssert.AreEqual(new[] { "Duplicate drop" }, Titles(Inventory(10), After(95)));
        Assert.IsEmpty(Titles(After(35), After(35)));
        Assert.IsEmpty(Titles(null, After(35)));
    }
}
