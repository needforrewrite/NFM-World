using TightPack;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;
using f64Vector3 = FixedMathSharp.Vector3d;

namespace NFMWorld.Library.Test;

[TestClass]
public class DeathmatchTests
{
    private static readonly Guid PlayerA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PlayerB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class ServerContext(BackendStage stage) : IServerGamemodeContext
    {
        public BackendStage CurrentStage { get; } = stage;
        public List<ReadOnlyMemory<byte>> Events { get; } = [];

        public f64Vector3? GetPlayerPosition(Guid playerId) => null;

        public bool? IsPlayerWasted(Guid playerId) => null;

        public void BroadcastEvent(ReadOnlyMemory<byte> payload) => Events.Add(payload);
    }

    private static ServerSidePlayerInfo Player(Guid id, string name) => new()
    {
        Id = id,
        PlayerName = name,
        CarName = "nfmm/2000tornados",
        Color = new Color3(255, 0, 0)
    };

    private static (BaseGamemodeFactory Factory, IServerGamemode Server, ServerContext Context) CreateServer(
        int minutes = 1
    )
    {
        TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

        var factory = GamemodeFactory.Create(
            "nfmm/deathmatch",
            new Dictionary<string, object> { ["minutes"] = minutes.ToString(), ["respawn"] = "5" }
        );
        var context = new ServerContext(new BackendStage("deathmatch-test", new StageLoader()));
        var server = factory.CreateServerGamemode(
            new ServerGamemodeParameters
            {
                // A concrete List, as the real hosts pass: the sandbox cannot enumerate the
                // compiler's collection-expression type.
                Players = new List<ServerSidePlayerInfo> { Player(PlayerA, "A"), Player(PlayerB, "B") }
            },
            context
        );

        Assert.IsNotNull(server);
        server.Begin();
        server.StartRace();
        for (var i = 0; i <= 3 * GamemodeUtils.ServerCountdownInterval; i++)
            server.GameTick();

        return (factory, server, context);
    }

    private static void SendDeath(
        BaseGamemodeFactory factory,
        IServerGamemode server,
        Guid sender,
        int victimSlot,
        int killerSlot
    )
    {
        var type = ((NativeGamemodeFactory)factory).Plugin.Assembly.GetExportedTypes()
            .Single(candidate => candidate.Name == "DeathEvent");
        var payload = TightPackSerializer.SerializeUntyped(
            type.BaseType!,
            Activator.CreateInstance(type, victimSlot, killerSlot)
        );
        server.OnClientEvent(sender, payload);
    }

    [TestMethod]
    public void OwnerDeathReport_CreditsTheExistingKillerIndex()
    {
        var (factory, server, context) = CreateServer();

        try
        {
            SendDeath(factory, server, PlayerA, victimSlot: 0, killerSlot: 1);
            // B's death is self-inflicted, so a missing frag cannot hide behind the death tie-break.
            SendDeath(factory, server, PlayerB, victimSlot: 1, killerSlot: 1);

            for (var i = 0; i <= 60 * GamemodeUtils.ServerTps; i++)
                server.GameTick();

            var snapshot = server.GetStateSnapshot();
            Assert.IsTrue(snapshot.HasValue);
            Assert.IsTrue(snapshot.Value.IsFinished);
            Assert.IsNotNull(snapshot.Value.Results);
            var standings = snapshot.Value.Results.Value.Standings;

            Assert.AreEqual(PlayerB, standings[0].PlayerId, "B's frag should outrank the death tie-break");
            Assert.AreEqual(PlayerA, standings[1].PlayerId);
        }
        finally
        {
            server.End();
            factory.End();
        }
    }
}
