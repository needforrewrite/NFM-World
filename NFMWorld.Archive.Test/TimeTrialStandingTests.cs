namespace NFMWorld.Archive.Test;

[TestClass]
public class TimeTrialStandingTests
{
    private static TimeTrialBoardRow Row(int id, string username, int ticks) => new(id, username, ticks);

    private static readonly TimeTrialBoardRow[] Board = [Row(1, "alpha", 100), Row(2, "bravo", 120), Row(3, "charlie", 140)];

    [TestMethod]
    public void NewEntryMidBoard_TakesItsPlaceAndDisplacesThePreviousOccupant()
    {
        var standing = TimeTrialStanding.For(Board, uploaderRowId: null, totalTicks: 110);

        Assert.AreEqual(2, standing.Position);
        Assert.AreEqual(4, standing.Total);
        Assert.AreEqual("bravo", standing.DisplacedUsername);
        Assert.IsFalse(standing.IsBoardRecord);
    }

    [TestMethod]
    public void NewEntryFirst_IsTheRecordAndDisplacesTheOldLeader()
    {
        var standing = TimeTrialStanding.For(Board, uploaderRowId: null, totalTicks: 90);

        Assert.AreEqual(1, standing.Position);
        Assert.AreEqual(4, standing.Total);
        Assert.AreEqual("alpha", standing.DisplacedUsername);
        Assert.IsTrue(standing.IsBoardRecord);
    }

    [TestMethod]
    public void NewEntryLast_HasNoDisplacedDriver()
    {
        var standing = TimeTrialStanding.For(Board, uploaderRowId: null, totalTicks: 200);

        Assert.AreEqual(4, standing.Position);
        Assert.AreEqual(4, standing.Total);
        Assert.IsNull(standing.DisplacedUsername);
        Assert.IsFalse(standing.IsBoardRecord);
    }

    [TestMethod]
    public void OnlyEntry_IsFirstAndLast()
    {
        var standing = TimeTrialStanding.For([], uploaderRowId: null, totalTicks: 100);

        Assert.AreEqual(1, standing.Position);
        Assert.AreEqual(1, standing.Total);
        Assert.IsNull(standing.DisplacedUsername);
        Assert.IsTrue(standing.IsBoardRecord);
    }

    [TestMethod]
    public void NewEntryTyingAnIncumbent_LandsAfterIt()
    {
        var standing = TimeTrialStanding.For([Row(1, "alpha", 100), Row(2, "bravo", 120)], null, 100);

        Assert.AreEqual(2, standing.Position);
        Assert.AreEqual(3, standing.Total);
        Assert.AreEqual("bravo", standing.DisplacedUsername);
        Assert.IsTrue(standing.IsBoardRecord);
    }

    [TestMethod]
    public void ImprovementOvertakingOthers_ShowsTheDisplacedDriver()
    {
        var standing = TimeTrialStanding.For(Board, uploaderRowId: 2, totalTicks: 90);

        Assert.AreEqual(1, standing.Position);
        Assert.AreEqual(3, standing.Total);
        Assert.AreEqual("alpha", standing.DisplacedUsername);
        Assert.IsTrue(standing.IsBoardRecord);
    }

    [TestMethod]
    public void ImprovementKeepingItsPlace_DisplacesNobody()
    {
        var standing = TimeTrialStanding.For(Board, uploaderRowId: 2, totalTicks: 110);

        Assert.AreEqual(2, standing.Position);
        Assert.AreEqual(3, standing.Total);
        Assert.IsNull(standing.DisplacedUsername);
        Assert.IsFalse(standing.IsBoardRecord);
    }

    [TestMethod]
    public void ImprovementStayingLast_HasNoDisplacedDriver()
    {
        var standing = TimeTrialStanding.For(Board, uploaderRowId: 3, totalTicks: 130);

        Assert.AreEqual(3, standing.Position);
        Assert.AreEqual(3, standing.Total);
        Assert.IsNull(standing.DisplacedUsername);
        Assert.IsFalse(standing.IsBoardRecord);
    }

    [TestMethod]
    public void ReactivatedRowTyingAnOlderId_KeepsItsIdOrder()
    {
        // The uploader's outdated row (id 1) was off the board; its current time ties alpha's (id 2).
        var standing = TimeTrialStanding.For([Row(2, "alpha", 100), Row(3, "bravo", 120)], uploaderRowId: 1, totalTicks: 100);

        Assert.AreEqual(1, standing.Position);
        Assert.AreEqual(3, standing.Total);
        Assert.AreEqual("alpha", standing.DisplacedUsername);
        Assert.IsTrue(standing.IsBoardRecord);
    }
}
