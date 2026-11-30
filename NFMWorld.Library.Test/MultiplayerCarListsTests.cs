using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Library.Test;

/// <summary>
/// Published archive lists as car pools. The registry is process-wide, so every test restores it.
/// </summary>
[TestClass]
public class MultiplayerCarListsTests
{
    private static string Hash(char digit) => new(digit, 64);

    [TestCleanup]
    public void ResetRegistry() => MultiplayerCarLists.Replace([]);

    [TestMethod]
    public void ListRestriction_ResolvesByImmutableId_AndChecksArchiveMembership()
    {
        var member = "archive/" + Hash('a');
        var stranger = "archive/" + Hash('b');
        MultiplayerCarLists.Replace([new MultiplayerCarList("0123456789abcdef0123456789abcdef", "Elo S", [member])]);

        var restriction = MultiplayerCarRestriction.Find("list:0123456789abcdef0123456789abcdef");

        Assert.IsNotNull(restriction);
        Assert.AreEqual("Elo S", restriction.Label);
        // Same instance on every resolution: the picker reopens itself when two resolutions of one
        // list compare unequal, which a per-call HashSet made them do.
        Assert.AreSame(restriction, MultiplayerCarRestriction.Find("list:0123456789abcdef0123456789abcdef"));
        Assert.IsTrue(restriction.Allows(member));
        Assert.IsFalse(restriction.Allows(stranger));
        Assert.IsFalse(restriction.Allows("nfmm/radicalone"));
        Assert.AreEqual(member, restriction.PickBotCar());
    }

    [TestMethod]
    public void AStockListMemberUsesTheShippedCarIdentity()
    {
        const string radicalOne = "nfmm/radicalone";
        var stockHash = Hash('a');
        var uploadHash = Hash('b');
        var stockAlias = "archive/" + stockHash;
        var uploadIdentity = "archive/" + uploadHash;
        var remote = new RemoteAssetList(
            "mixed-pool",
            "Mixed pool",
            null,
            "Car",
            2,
            [stockHash, uploadHash],
            [new ArchiveListReference(stockHash, radicalOne), new ArchiveListReference(uploadHash, null)]
        );
        var list = MultiplayerCarLists.ResolveList(remote);
        MultiplayerCarLists.Replace([list]);

        var restriction = MultiplayerCarLists.FindRestriction(remote.PublicId)!;
        CollectionAssert.AreEqual(new[] { radicalOne, uploadIdentity }, list.Cars.ToArray());
        Assert.IsTrue(restriction.Allows(radicalOne));
        Assert.IsTrue(restriction.Allows(uploadIdentity));
        Assert.IsFalse(restriction.Allows(stockAlias));
        Assert.AreEqual(radicalOne, restriction.ResolveSavedCar(stockAlias));
        Assert.AreEqual(radicalOne, restriction.PickBotCar());

        var oldList = MultiplayerCarLists.ResolveList(remote with { Members = null });
        CollectionAssert.AreEqual(new[] { stockAlias, uploadIdentity }, oldList.Cars.ToArray());
    }

    [TestMethod]
    public void UnknownList_IsRefusedRatherThanWideningToAllCars()
    {
        MultiplayerCarLists.Replace([]);

        Assert.IsNull(MultiplayerCarRestriction.Find("list:missing"));
        // The unrestricted pool is unaffected by the registry.
        Assert.IsTrue(MultiplayerCarRestriction.Find("all")!.Allows("archive/" + Hash('c')));
    }
}
