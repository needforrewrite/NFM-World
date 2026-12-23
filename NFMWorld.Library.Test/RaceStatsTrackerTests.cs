using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Library.Test;

[TestClass]
public class RaceStatsTrackerTests
{
    [TestMethod]
    public void CreditsKillsBySlot_AndCountsEachCheckpointOnce()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var players = new Dictionary<byte, ServerSidePlayerInfo>
        {
            [3] = new() { Id = second, PlayerName = "b", CarName = "nfmm/radicalone", Color = default },
            [1] = new() { Id = first, PlayerName = "a", CarName = "nfmm/radicalone", Color = default }
        };
        var tracker = new RaceStatsTracker();

        tracker.Progress(first, 0, 1);
        tracker.Progress(first, 0, 1);
        tracker.Progress(first, 1, 0);
        tracker.Progress(first, 0, 1);
        tracker.Wasted(players, second, 1);
        tracker.Wasted(players, first, 1); // own car: no kill

        var standings = tracker.Apply(new RaceResults
        {
            GamemodeId = DefaultGamemodes.PvP,
            RaceDuration = TimeSpan.Zero,
            Standings =
            [
                new RaceStanding { PlayerId = first, FinishPosition = 0 },
                new RaceStanding { PlayerId = second, FinishPosition = 1 }
            ]
        }).Standings;

        Assert.AreEqual(2, standings[0].Checkpoints);
        Assert.AreEqual(1, standings[0].Kills);
        Assert.AreEqual(1, standings[0].Deaths);
        CollectionAssert.AreEqual(new[] { second }, standings[0].Killed);
        Assert.AreEqual(1, standings[1].Deaths);
        Assert.AreEqual(0, standings[1].Kills);
    }
}
