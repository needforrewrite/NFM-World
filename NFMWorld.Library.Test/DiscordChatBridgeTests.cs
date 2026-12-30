using System.Net;
using System.Text.Json;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

/// <summary>
/// The lobby &lt;-&gt; Discord chat bridge: Discord lines land in the room tagged with their
/// author, lobby room lines go out through the webhook, and nothing echoes back.
/// </summary>
[TestClass]
public class DiscordChatBridgeTests
{
    private const ulong ChannelId = 123456789;

    private sealed class RecordingTransport : IMultiplayerServerTransport
    {
        public List<(uint ClientIndex, S2C_LobbyChatMessage Message)> Chat { get; } = [];
        public IReadOnlyCollection<uint> Connections => [];
        public event EventHandler<(uint ClientIndex, IPacketClientToServer Packet)>? PacketReceived;
        public event EventHandler<uint>? ClientConnecting;
        public event EventHandler<uint>? ClientConnected;
        public event EventHandler<uint>? ClientDisconnected;

        public void SendPacketToClient<T>(uint clientIndex, T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
        {
        }

        public void SendPacketToClients<T>(
            ReadOnlySpan<uint> clientIndices,
            T packet,
            bool reliable = true
        ) where T : IPacketServerToClient<T>
        {
            if (packet is not S2C_LobbyChatMessage chat)
                return;
            foreach (var index in clientIndices)
                Chat.Add((index, chat));
        }

        public void BroadcastPacket<T>(T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
        {
        }

        public void DisconnectClient(uint clientIndex)
        {
        }

        public void Start()
        {
        }

        public void Stop()
        {
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public TaskCompletionSource Posted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            Posted.TrySetResult();

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private sealed record Fixture(
        ChatManager Chat,
        RecordingTransport Transport,
        DiscordChatBridge Bridge,
        RecordingHandler Handler,
        PlayerRegistry.ClientInfo Alice
    ) : IDisposable
    {
        public void Dispose() => Bridge.Dispose();
    }

    private static Fixture Create()
    {
        var players = new PlayerRegistry();
        var transport = new RecordingTransport();
        var chat = new ChatManager(transport, players);
        var handler = new RecordingHandler();
        var bridge = new DiscordChatBridge(
            chat,
            new DiscordChatBridgeConfig("https://discord.test/webhook", "test-token", ChannelId),
            new HttpClient(handler, disposeHandler: false)
        );
        chat.DiscordBridge = bridge;

        var alice = players.GetOrAdd(1);
        alice.IsAuthenticated = true;
        alice.AccountId = 1;
        alice.Name = "alice";
        alice.Color = new Color3(10, 20, 30);

        return new Fixture(chat, transport, bridge, handler, alice);
    }

    [TestMethod]
    public void DiscordMessage_InTheBridgedChannel_ReachesTheRoomWithItsAuthor()
    {
        using var fixture = Create();

        var accepted = fixture.Bridge.ReceiveDiscordMessage(ChannelId, 42, "dave", false, false, "hello from discord");

        Assert.IsTrue(accepted);
        var line = fixture.Transport.Chat.Single().Message;
        Assert.AreEqual("[Discord] dave", line.Sender);
        Assert.AreEqual(DiscordChatBridge.SenderGuid(42), line.SenderId);
        Assert.AreNotEqual(Guid.Empty, line.SenderId);
        Assert.AreEqual("hello from discord", line.Message);
        Assert.AreEqual(0u, line.SessionId);
    }

    [TestMethod]
    [DataRow(999UL, 42UL, false, false)]
    [DataRow(123456789UL, 42UL, true, false)]
    [DataRow(123456789UL, 42UL, false, true)]
    [DataRow(123456789UL, 0UL, false, false)]
    public void DiscordMessage_FromElsewhereOrABot_IsRefused(ulong channel, ulong author, bool isBot, bool isWebhook)
    {
        using var fixture = Create();

        var accepted = fixture.Bridge.ReceiveDiscordMessage(channel, author, "dave", isBot, isWebhook, "hello");

        Assert.IsFalse(accepted);
        Assert.IsEmpty(fixture.Transport.Chat);
    }

    [TestMethod]
    public void DiscordMessage_EmptyContent_IsRefused()
    {
        using var fixture = Create();

        Assert.IsFalse(fixture.Bridge.ReceiveDiscordMessage(ChannelId, 42, "dave", false, false, "  \n "));
        Assert.IsEmpty(fixture.Transport.Chat);
    }

    [TestMethod]
    public void SenderGuid_IsStablePerUserAndDistinctBetweenUsers()
    {
        Assert.AreEqual(DiscordChatBridge.SenderGuid(7), DiscordChatBridge.SenderGuid(7));
        Assert.AreNotEqual(DiscordChatBridge.SenderGuid(7), DiscordChatBridge.SenderGuid(8));
    }

    [TestMethod]
    public async Task RoomChat_PostsToTheWebhookWithTheSendersName()
    {
        using var fixture = Create();

        await fixture.Bridge.RelayRoomChatAsync("alice", "hello discord");
        using var payload = JsonDocument.Parse(fixture.Handler.Bodies.Single());
        Assert.AreEqual("alice", payload.RootElement.GetProperty("username").GetString());
        Assert.AreEqual("hello discord", payload.RootElement.GetProperty("content").GetString());
        Assert.AreEqual(0, payload.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
    }

    [TestMethod]
    public async Task RoomChat_SentThroughChatManager_IsRelayedOnce()
    {
        using var fixture = Create();

        var sent = fixture.Chat.SendChatMessage(fixture.Alice.Id, "hi room", 0);

        Assert.IsNotNull(sent);
        await fixture.Handler.Posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.HasCount(1, fixture.Handler.Bodies);
    }

    [TestMethod]
    public async Task MatchChat_SentThroughChatManager_IsNotRelayed()
    {
        using var fixture = Create();
        fixture.Alice.InSession = ((byte)0, 9u);

        var sent = fixture.Chat.SendChatMessage(fixture.Alice.Id, "match only", 9);

        Assert.IsNotNull(sent);
        await Task.Delay(200);
        Assert.IsEmpty(fixture.Handler.Bodies);
    }

    [TestMethod]
    public void DiscordInbound_DoesNotEchoBackToTheWebhook()
    {
        using var fixture = Create();

        fixture.Bridge.ReceiveDiscordMessage(ChannelId, 42, "dave", false, false, "hello from discord");

        Assert.IsEmpty(fixture.Handler.Bodies);
    }

    [TestMethod]
    public void WebhookUsername_MasksDiscordSoThePostIsNotRefused()
    {
        Assert.AreEqual("my d*** fan", DiscordChatBridge.WebhookUsername("my Discord fan"));
        Assert.AreEqual("alice", DiscordChatBridge.WebhookUsername("alice"));
    }

    [TestMethod]
    public void Config_RequiresBotTokenAndChannelForInbound()
    {
        Assert.IsFalse(new DiscordChatBridgeConfig(null, "token", null).InboundEnabled);
        Assert.IsFalse(new DiscordChatBridgeConfig(null, null, 5).InboundEnabled);
        Assert.IsTrue(new DiscordChatBridgeConfig(null, "token", 5).InboundEnabled);
        Assert.IsFalse(new DiscordChatBridgeConfig(null, "token", 0).InboundEnabled);
    }

    [TestMethod]
    public void GatewayIntents_AreTheMinimalSetForGuildMessageContent()
    {
        // GUILD_MESSAGES (1 << 9) | MESSAGE_CONTENT (1 << 15), and nothing else: no Guilds,
        // members, presences or voice subscriptions the bridge never reads.
        Assert.AreEqual(512 | 32768, Convert.ToInt64(DiscordChatBridge.RequiredIntents));
    }
}
