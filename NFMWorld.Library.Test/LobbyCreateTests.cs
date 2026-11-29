using CommunityToolkit.HighPerformance.Buffers;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

/// <summary>
/// Filling a session's free slots with bots, and reading a gamemode's config schema for the
/// create dialog. Both were new ground: the dialog hardcoded its only option, and nothing ever
/// created a bot in a lobby.
/// </summary>
[TestClass]
public class LobbyCreateTests
{
    private const string AnyCar = "nfmm/radicalone";

    private static ServerSidePlayerInfo Human(string name) => new()
    {
        Id = Guid.NewGuid(), PlayerName = name, CarName = AnyCar, Color = default
    };

    /// <summary>
    /// Bots take free slots without displacing a human.
    /// </summary>
    [TestMethod]
    public void PlaceBots_FillsOnlyTheSlotsHumansDidNotTake()
    {
        var creator = Human("creator");

        var bots = SessionBots.Place([0, 1], count: 3, ownerId: creator.Id);

        CollectionAssert.AreEquivalent(
            new byte[] { 2, 3, 4 },
            bots.Keys.ToArray(),
            "bots fill the first free slots and never displace a human"
        );
        Assert.IsTrue(bots.Values.All(b => b.IsBot));
        Assert.IsTrue(
            bots.Values.All(b => b.OwnerId == creator.Id),
            "the client that fielded them simulates them"
        );
    }

    [TestMethod]
    public void PlaceBots_StopsAtTheSlotLimit()
    {
        var bots = SessionBots.Place([], count: 100, ownerId: Guid.NewGuid());

        Assert.HasCount(MatchGameplayInfo.MaxPlayers, bots);
    }

    /// <summary>
    /// The create dialog renders whatever a gamemode declares. It used to hardcode
    /// <c>constraint=both</c>, so a plugin's own options could never be chosen.
    /// </summary>
    [TestMethod]
    public void GamemodeCatalog_ReadsThePvpConfigOptions()
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        var properties = GamemodeCatalog.ConfigProperties(DefaultGamemodes.PvP);

        var constraint = properties.Single(p => p.Name == "constraint");
        CollectionAssert.AreEquivalent(
            new[] { "racing", "wasting", "both" },
            constraint.Options.Select(o => o.Value).ToArray()
        );
    }

    [TestMethod]
    public void MultiplayerGamemodes_OfferPvpAndRocket()
    {
        CollectionAssert.AreEqual(
            new[] { DefaultGamemodes.PvP, DefaultGamemodes.Rocket },
            MultiplayerContentPolicy.Gamemodes.ToArray()
        );
    }

    [TestMethod]
    public void GamemodeCatalog_DescribesTimeTrial()
    {
        Assert.AreEqual("Time Trial", GamemodeCatalog.DisplayName(DefaultGamemodes.TimeTrial));
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        Assert.IsEmpty(GamemodeCatalog.ConfigProperties(DefaultGamemodes.TimeTrial));
    }

    [TestMethod]
    public void GhostRacingPreset_AppliesRacingRulesThroughTheCreateSchema()
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);
        var fields = GamemodeCatalog.ConfigFields(DefaultGamemodes.PvP);
        var ghostField = fields.Single(field => field.Name == "ghost_racing");
        var preset = GamemodeCatalog.PvpPresets.Single(preset => preset.GhostRacing);
        var rules = preset.Apply(fields);

        Assert.IsTrue(ghostField.IsVisible(rules.GetValueOrDefault));
        Assert.AreEqual("racing", rules["constraint"]);
        Assert.AreEqual("on", rules[ghostField.Name]);
        Assert.AreEqual("all", rules[MultiplayerCarRestriction.RuleName]);
        Assert.IsTrue(preset.Matches(fields, rules));

        rules["constraint"] = "both";
        Assert.IsFalse(ghostField.IsVisible(rules.GetValueOrDefault));
        Assert.IsFalse(preset.Matches(fields, rules));
    }

    [TestMethod]
    public void GamemodeCatalog_MissingPluginYieldsNoOptions()
    {
        NFMWorldLibrary.TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        Assert.IsEmpty(GamemodeCatalog.ConfigProperties("nfmm/does-not-exist"));
    }

    /// <summary>
    /// The bot count is transmitted separately from the total field capacity.
    /// </summary>
    [TestMethod]
    public void CreateSession_RoundTripsTheBotCount()
    {
        var sent = new C2S_CreateSession
        {
            StageName = "nfmm/road",
            MaxPlayers = 4,
            GameMode = DefaultGamemodes.PvP,
            GameModeParameters = new() { ["constraint"] = "wasting" },
            Bots = 2
        };

        using var buffer = new ArrayPoolBufferWriter<byte>();
        ((IReadableWritable<C2S_CreateSession>)sent).Write(buffer);
        var received = (C2S_CreateSession)MultiplayerUtils.TryDeserializeC2SPacket(1, buffer.WrittenMemory)!;

        Assert.AreEqual(4, received.MaxPlayers);
        Assert.AreEqual(2, received.Bots);
        Assert.AreEqual("wasting", received.GameModeParameters["constraint"]);
    }
}
