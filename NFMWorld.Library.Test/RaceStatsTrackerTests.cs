using NFMWorldLibrary;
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

    private const int Health = 1000;
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private static readonly Dictionary<byte, ServerSidePlayerInfo> Roster = new()
    {
        [0] = new() { Id = A, PlayerName = "a", CarName = "nfmm/nimi", Color = default },
        [1] = new() { Id = B, PlayerName = "b", CarName = "nfmm/king", Color = default }
    };

    private readonly RaceStatsTracker _race = new();
    private uint _tick;

    /// <summary>Reports B's car, blaming A for any new damage.</summary>
    private void Hurt(int damage, bool wasted = false, bool outside = false, uint ticks = 1, int source = 1)
        => Send(B, damage, wasted, outside, ticks, source);

    private void Send(
        Guid player,
        int damage = 0,
        bool wasted = false,
        bool outside = false,
        uint ticks = 1,
        int source = 0,
        uint stunt = 0,
        int powerup = 0,
        int power = 98,
        bool grounded = true,
        bool bounce = false
    )
    {
        var frame = new CarFrame { Damage = damage, Power = power };
        frame.TheBitFlags.Wasted = wasted;
        frame.TheBitFlags.Mtouch = grounded;
        frame.TheBitFlags.Up = frame.TheBitFlags.Down = bounce;
        _race.Observe(
            Roster,
            player,
            new PlayerState
            {
                CarFrame = frame, Ticks = _tick += ticks, DamageSource = source, CurrentTime = DateTimeOffset.UnixEpoch,
                CompletedStunt = new() { Sequence = stunt, Powerup = powerup }
            },
            Health,
            outside
        );
    }

    private Dictionary<RaceFeat, int> Feats(Guid player, out RaceStanding standing)
    {
        standing = _race.Apply(new RaceResults
        {
            GamemodeId = DefaultGamemodes.PvP, RaceDuration = TimeSpan.Zero,
            Standings = [new RaceStanding { PlayerId = player, FinishPosition = 0 }]
        }).Standings[0];

        return (standing.Feats ?? []).ToDictionary(feat => feat.Feat, feat => feat.Count);
    }

    private Dictionary<RaceFeat, int> Feats(Guid player) => Feats(player, out _);

    [TestMethod]
    public void OneHitOnAnUndamagedCar_IsAnAssassination_ButWearingItDownIsNot()
    {
        Hurt(0);
        Hurt(400);
        Hurt(Health, wasted: true);
        Assert.AreEqual(1, Feats(A)[RaceFeat.Assassination]);

        Hurt(0);
        Hurt(400);
        Hurt(Health, wasted: true, ticks: 60);
        Assert.AreEqual(1, Feats(A)[RaceFeat.Assassination]);
    }

    [TestMethod]
    public void DamageAcrossLives_AddsUpToOneOverkill_AndNamesTheAttacker()
    {
        Hurt(0);
        Hurt(Health, wasted: true, ticks: 60);
        Assert.IsFalse(Feats(A).ContainsKey(RaceFeat.Overkill));
        Hurt(0);
        Hurt(600);
        Hurt(900);

        Assert.AreEqual(1, Feats(A)[RaceFeat.Overkill]);
        Feats(B, out var victim);
        CollectionAssert.AreEqual(new[] { A }, victim.HitBy);
    }

    [TestMethod]
    public void Fixing_IsCloseOnlyNearDeath_AndRevivalNeedsADeath()
    {
        Hurt(500);
        Hurt(0);
        Assert.IsFalse(Feats(B).ContainsKey(RaceFeat.CloseFix));
        Hurt(960);
        Hurt(0);
        Assert.AreEqual(1, Feats(B)[RaceFeat.CloseFix]);
        Hurt(Health, wasted: true);
        Hurt(0);
        Assert.AreEqual(1, Feats(B)[RaceFeat.Revived]);
        Assert.AreEqual(1, Feats(B)[RaceFeat.CloseFix]);
    }

    [TestMethod]
    public void EndState_TellsUndamagedFromNearlyWasted()
    {
        Send(A);
        Hurt(0);
        Hurt(950);
        Assert.IsTrue(Feats(A).ContainsKey(RaceFeat.Undamaged));
        Assert.IsTrue(Feats(B).ContainsKey(RaceFeat.NearlyWasted));
        Assert.IsFalse(Feats(B).ContainsKey(RaceFeat.Undamaged));
        Hurt(Health, wasted: true);
        Assert.IsFalse(Feats(B).ContainsKey(RaceFeat.NearlyWasted));
    }

    [TestMethod]
    public void LeavingTheStage_CreditsWhoeverHitTheCar_OncePerExit()
    {
        Hurt(100);
        Hurt(100, outside: true);
        Hurt(100, outside: true);
        Hurt(100);
        Hurt(100, outside: true, source: 0);
        Assert.AreEqual(1, Feats(A)[RaceFeat.Launch]);
    }

    [TestMethod]
    public void Stunts_CountOncePerSequence_AndAWeakOneBreaksTheStreak()
    {
        Send(A);
        for (uint i = 1; i <= 4; i++)
            Send(A, stunt: i, powerup: 40);
        Send(A, stunt: 5, powerup: 5, power: 50);
        for (uint i = 6; i <= 9; i++)
            Send(A, stunt: i, powerup: 40);
        Assert.IsFalse(Feats(A).ContainsKey(RaceFeat.PowerStreak));

        Send(A, stunt: 10, powerup: 151);
        Send(A, stunt: 10, powerup: 151);
        Assert.AreEqual(1, Feats(A)[RaceFeat.PowerStreak]);
        Assert.AreEqual(1, Feats(A)[RaceFeat.SuperStar]);
    }

    [TestMethod]
    public void AerialBounces_MustBeTenPressesWithoutLanding()
    {
        void Bounce(int times)
        {
            for (var i = 0; i < times; i++)
            {
                Send(A, grounded: false, bounce: true);
                Send(A, grounded: false, bounce: true);
                Send(A, grounded: false);
            }
        }

        Bounce(9);
        Send(A);
        Bounce(9);
        Assert.IsFalse(Feats(A).ContainsKey(RaceFeat.BounceChain));
        Bounce(1);
        Assert.AreEqual(1, Feats(A)[RaceFeat.BounceChain]);
    }

    [TestMethod]
    public void FinalKill_GoesToTheLastKiller()
    {
        _race.Wasted(Roster, B, 1);
        Assert.IsTrue(Feats(A).ContainsKey(RaceFeat.FinalKill));
        _race.Wasted(Roster, B, 0);
        Assert.IsFalse(Feats(A).ContainsKey(RaceFeat.FinalKill));
    }
}
