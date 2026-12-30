using CommunityToolkit.HighPerformance;
using CommunityToolkit.HighPerformance.Buffers;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using TightPack;

namespace NFMWorld.Library.Test.Anticheat;

/// <summary>The guarded handshake, heartbeat and traffic encryption, over an in-memory link the tests can tamper with.</summary>
[TestClass]
public class SecureTransportTests
{
    private static readonly Guid Token = Guid.NewGuid();

    private static byte[] Frame<T>(T packet) where T : IReadableWritable<T>, ITightPackable<T>, IPacket
    {
        using var writer = new ArrayPoolBufferWriter<byte>();
        writer.Write(packet.Opcode);
        packet.Write(writer);

        return writer.WrittenSpan.ToArray();
    }

    private sealed class Server : BaseMultiplayerServerTransport
    {
        private readonly bool _encrypts;
        public Client Peer = null!;
        public readonly List<IPacketClientToServer> Received = [];
        public readonly List<byte[]> Wire = [];
        public readonly List<GuardFlags> Reports = [];
        public bool Hold;
        public bool Dropped;

        public Server(FakeGuard? guard, bool encrypts, TimeProvider clock)
        {
            _encrypts = encrypts;
            Clock = clock;
            if (guard is not null)
                Guard = guard;
            JoinTokenById = id => id.AsSpan().SequenceEqual(SecureChannel.TokenId(Token)) ? Token : null;
            PacketReceived += (_, e) => Received.Add(e.Packet);
            GuardReported += (_, flags) => Reports.Add(flags);
        }

        protected override bool EncryptsPayloads => _encrypts;
        public override IReadOnlyCollection<uint> Connections => [1];

        public override event EventHandler<uint>? ClientConnecting
        {
            add { }
            remove { }
        }

        public override event EventHandler<uint>? ClientConnected
        {
            add { }
            remove { }
        }

        public override event EventHandler<uint>? ClientDisconnected
        {
            add { }
            remove { }
        }

        public void Deliver(byte[] frame) => ReceivePacket(1, frame);

        public override void SendRawPacketToClients(ReadOnlySpan<uint> clientIndices, ReadOnlySpan<byte> span, bool reliable)
        {
            Wire.Add(span.ToArray());
            if (!Hold)
                Peer.Deliver(span.ToArray());
        }

        public override void DisconnectClient(uint clientIndex) => Dropped = true;

        public override void Start()
        {
        }

        public override void Stop()
        {
        }
    }

    private sealed class Client(TransportSecurity security, bool encrypts) : BaseMultiplayerClientTransport(security)
    {
        public Server Peer = null!;
        public readonly List<byte[]> Wire = [];
        public Func<byte[], byte[]?> Tamper = frame => frame;

        protected override bool EncryptsPayloads => encrypts;
        public void Connect() => State = ClientState.Connected;
        public void Drop() => State = ClientState.Disconnected;
        public void Deliver(byte[] frame) => ReceivePacket(frame);

        protected override void SendRawPacketToServer(ReadOnlySpan<byte> span, bool reliable)
        {
            Wire.Add(span.ToArray());
            if (Tamper(span.ToArray()) is { } frame)
                Peer.Deliver(frame);
        }
    }

    /// <summary>A clock whose timers fire when the test moves it.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _ms = 1_000;
        private readonly List<ManualTimer> _timers = [];

        public override long GetTimestamp() => _ms;
        public override long TimestampFrequency => 1000;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, (long)period.TotalMilliseconds)
            {
                Next = _ms + (long)dueTime.TotalMilliseconds
            };
            _timers.Add(timer);

            return timer;
        }

        public void Advance(long ms)
        {
            var end = _ms + ms;

            while (_timers.MinBy(t => t.Next) is { } timer && timer.Next <= end)
            {
                _ms = timer.Next;
                timer.Next += timer.Period;
                timer.Callback(timer.State);
            }

            _ms = end;
        }

        private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state, long period) : ITimer
        {
            public TimerCallback Callback => callback;
            public object? State => state;
            public long Period => period;
            public long Next;
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() => clock._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();

                return default;
            }
        }
    }

    private sealed class Link
    {
        public readonly FakeGuard ClientGuard = new();
        public readonly ManualClock Clock = new();
        public readonly Server Server;
        public readonly Client Client;

        public Link(
            bool encrypts = false,
            bool verified = true,
            bool requireSecured = false,
            IAnticheat? clientGuard = null,
            Guid? token = null
        )
        {
            Server = new Server(verified ? new FakeGuard() : null, encrypts, Clock);
            Client = new Client(new TransportSecurity(requireSecured, token ?? Token, clientGuard ?? ClientGuard), encrypts);
            Server.Peer = Client;
            Client.Peer = Server;
        }

        public Link Connected()
        {
            Client.Connect();
            Assert.IsTrue(Client.HandshakeAccepted, Client.FatalError);

            return this;
        }
    }

    private static readonly C2S_Authenticate Hello = new() { Token = "secret-token" };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Handshake_OfficialClient_IsVerified(bool encrypts)
    {
        var link = new Link(encrypts, requireSecured: true).Connected();
        link.Client.SendPacketToServer(Hello);
        link.Server.SendPacketToClient(1, new S2C_RaceCanStart());

        Assert.IsTrue(link.Client.IsSecured);
        Assert.HasCount(1, link.Server.Received);
        Assert.IsInstanceOfType<S2C_RaceCanStart>(link.Client.GetNewPackets().Single());
    }

    [TestMethod]
    [DataRow("flags")]
    [DataRow("build")]
    [DataRow("nonce")]
    [DataRow("key")]
    public void Handshake_AnyFieldChangedOnTheWay_IsRefused(string field)
    {
        var link = new Link();
        link.ClientGuard.Flags = GuardFlags.Debugger;
        link.Client.Tamper = frame =>
        {
            if ((sbyte)frame[0] != Protocol.HandshakeResponseOpcode)
                return frame;

            var response = TightPackSerializer.Deserialize<C2S_HandshakeResponse>(frame.AsSpan(1));
            if (field == "flags")
                response.Flags = 0;
            else if (field == "build")
                response.BuildId = "other";
            else if (field == "nonce")
                response.ClientNonce[0] ^= 1;
            else
                response.TransportKeyId = [1];

            return Frame(response);
        };
        link.Client.Connect();

        Assert.IsFalse(link.Client.HandshakeAccepted);
        Assert.StartsWith("Anti-cheat check failed: this build does not match", link.Client.FatalError);
        Assert.IsTrue(link.Server.Dropped);
        Assert.AreEqual(ClientState.Disconnected, link.Client.State);
    }

    [TestMethod]
    public void Handshake_BuildFromAnotherRelease_IsRefused()
    {
        var link = new Link(clientGuard: new FakeGuard(seed: 5));
        link.Client.Connect();
        Assert.StartsWith("Anti-cheat check failed: this build does not match", link.Client.FatalError);
    }

    [TestMethod]
    public void Handshake_BlockingFlag_IsRefusedWithItsReason()
    {
        var link = new Link();
        link.ClientGuard.Flags = GuardFlags.KnownCheat;
        link.Client.Connect();
        Assert.AreEqual("Anti-cheat check failed: a cheating program is running.", link.Client.FatalError);
    }

    [TestMethod]
    public void Handshake_ClientWithoutGuard_IsToldOnlyOfficialBuildsMayConnect()
    {
        var link = new Link(clientGuard: new UnavailableAnticheat());
        link.Client.Connect();
        Assert.AreEqual("This server only accepts official builds of NFM World.", link.Client.FatalError);
    }

    [TestMethod]
    public void Handshake_UnverifiedServer_AdmitsAnyBuildUnlessProofIsRequired()
    {
        var open = new Link(verified: false, clientGuard: new UnavailableAnticheat()).Connected();
        Assert.IsFalse(open.Client.IsSecured);

        var strict = new Link(verified: false, requireSecured: true);
        strict.Client.Connect();
        Assert.AreEqual("This server could not prove it is an official server.", strict.Client.FatalError);
    }

    [TestMethod]
    public void Handshake_OldClientOnAVerifiedServer_StillGetsTheUpdateMessage()
    {
        var link = new Link();
        link.Client.Tamper = _ => Frame(new C2S_Handshake { Version = Protocol.Version - 1 });
        link.Client.Connect();
        var reply = TightPackSerializer.Deserialize<S2C_Handshake>(link.Server.Wire.Single().AsSpan(1));
        Assert.IsFalse(reply.Accepted);
        Assert.Contains("Update the game", reply.Error!);
    }

    [TestMethod]
    public void Handshake_PacketsSentBeforeItEnds_ArriveAfterIt()
    {
        var link = new Link(encrypts: true);
        link.Server.Hold = true;
        link.Client.Connect();
        link.Client.SendPacketToServer(Hello);
        Assert.IsEmpty(link.Server.Received);

        link.Server.Hold = false;
        link.Client.Deliver(link.Server.Wire[0]);
        Assert.HasCount(1, link.Server.Received);
    }

    [TestMethod]
    public void Handshake_UnknownJoinToken_IsRefused()
    {
        var link = new Link(encrypts: true, token: Guid.NewGuid());
        link.Client.Connect();
        Assert.AreEqual("Anti-cheat check failed: the race server does not know this player.", link.Client.FatalError);
    }

    [TestMethod]
    public void Traffic_OnAnEncryptedLink_ShowsNothingReadable()
    {
        var link = new Link(encrypts: true).Connected();
        link.Client.Wire.Clear();
        link.Client.SendPacketToServer(Hello);
        var frame = link.Client.Wire.Single();
        Assert.AreEqual(SecureChannel.Marker, frame[0]);
        Assert.IsLessThan(0, frame.AsSpan().IndexOf("secret-token"u8));
    }

    [TestMethod]
    [DataRow("changed")]
    [DataRow("skipped")]
    [DataRow("plain")]
    [DataRow("repeated")]
    public void Traffic_TamperedReliableFrame_StopsTheConnection(string how)
    {
        var link = new Link(encrypts: true).Connected();
        var changed = false;
        link.Client.Tamper = frame =>
        {
            if (changed)
                return frame;
            changed = true;

            if (how == "skipped")
                return null;
            if (how == "plain")
                return Frame(Hello);
            if (how == "repeated")
                link.Server.Deliver([.. frame]);
            else
                frame[^1] ^= 1;

            return frame;
        };
        link.Client.SendPacketToServer(Hello);
        link.Client.SendPacketToServer(Hello);

        Assert.IsTrue(link.Server.Dropped);
        Assert.AreEqual("The connection was closed because its traffic could not be verified.", link.Client.FatalError);
        Assert.IsFalse(link.Client.IsReconnecting);
        Assert.IsLessThanOrEqualTo(1, link.Server.Received.Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Traffic_ServerFrameThatCannotBeVerified_StopsTheClient(bool plain)
    {
        var link = new Link(encrypts: true).Connected();
        link.Server.Hold = true;
        link.Server.SendPacketToClient(1, new S2C_RaceCanStart());
        var frame = link.Server.Wire[^1];
        frame[^1] ^= 1;
        link.Client.Deliver(plain ? Frame(new S2C_RaceCanStart()) : frame);

        Assert.AreEqual(BaseMultiplayerClientTransport.UnverifiedTraffic, link.Client.FatalError);
        Assert.IsEmpty(link.Client.GetNewPackets());
    }

    [TestMethod]
    public void Traffic_RepeatedOrLateUnreliableFrame_IsDroppedQuietly()
    {
        var link = new Link(encrypts: true).Connected();
        link.Server.Hold = true;
        var start = link.Server.Wire.Count;
        for (var i = 0; i < 1100; i++)
            link.Server.SendPacketToClient(1, new S2C_RaceCanStart(), reliable: false);
        link.Server.SendPacketToClient(1, new S2C_RaceCanStart());

        // The newest first, then the whole run again: only the first copy inside the window counts.
        link.Client.Deliver(link.Server.Wire[start + 1099]);
        for (var i = 0; i < 1100; i++)
            link.Client.Deliver(link.Server.Wire[start + i]);
        Assert.HasCount(1024, link.Client.GetNewPackets());

        // A reliable packet retransmitted after 1100 newer unreliable ones is still in order.
        link.Client.Deliver(link.Server.Wire[^1]);
        Assert.HasCount(1, link.Client.GetNewPackets());
        Assert.IsNull(link.Client.FatalError);
    }

    [TestMethod]
    public void Traffic_AfterReconnecting_UsesNewKeys()
    {
        var link = new Link(encrypts: true).Connected();
        link.Client.SendPacketToServer(Hello);
        var before = link.Client.Wire[^1];

        link.Client.Drop();
        var server = new Server(new FakeGuard(), true, link.Clock) { Peer = link.Client };
        link.Client.Peer = server;
        link.Client.Connect();
        link.Client.SendPacketToServer(Hello);

        Assert.HasCount(1, server.Received);
        CollectionAssert.AreNotEqual(before, link.Client.Wire[^1]);
    }

    [TestMethod]
    public void Heartbeat_ReportOnlyFlag_IsNotedOnceAndStaysConnected()
    {
        var link = new Link().Connected();
        link.ClientGuard.Flags = GuardFlags.UnknownModule;
        link.Clock.Advance(40_000);

        Assert.IsFalse(link.Server.Dropped);
        CollectionAssert.AreEqual(new[] { GuardFlags.UnknownModule }, link.Server.Reports);
    }

    [TestMethod]
    public void Heartbeat_BlockingFlag_Disconnects()
    {
        var link = new Link().Connected();
        link.ClientGuard.Flags = GuardFlags.Debugger;
        link.Clock.Advance(5_000);
        Assert.AreEqual("Anti-cheat check failed: a debugger is attached to the game.", link.Client.FatalError);
    }

    [TestMethod]
    public void Heartbeat_NoAnswerForThirtySeconds_Disconnects()
    {
        var link = new Link().Connected();
        link.Client.Tamper = _ => null;
        link.Clock.Advance(30_000);
        Assert.IsFalse(link.Server.Dropped);
        link.Clock.Advance(5_000);
        Assert.AreEqual("Anti-cheat check failed: the game stopped answering.", link.Client.FatalError);
    }

    // The client sends its real clock, which barely moves while the test's clock jumps a minute.
    [TestMethod]
    public void Heartbeat_ClientClockTooSlow_Disconnects()
    {
        var link = new Link().Connected();
        link.Clock.Advance(80_000);
        Assert.AreEqual("Anti-cheat check failed: the game's clock does not match real time.", link.Client.FatalError);
    }

    [TestMethod]
    public void HttpBody_OnlyOpensForItsOwnSecretPathAndNonce()
    {
        byte[] secret = [1, 2, 3, 4];
        var nonce = SecureHttpBody.NewNonce();
        byte[] body = [9, 8, 7];
        var data = SecureHttpBody.SealRequest(secret, "/create-race", nonce, body);

        CollectionAssert.AreEqual(body, SecureHttpBody.OpenRequest(secret, "/create-race", nonce, data));
        Assert.IsNull(SecureHttpBody.OpenRequest([1], "/create-race", nonce, data));
        Assert.IsNull(SecureHttpBody.OpenRequest(secret, "/race-chat", nonce, data));
        Assert.IsNull(SecureHttpBody.OpenRequest(secret, "/create-race", SecureHttpBody.NewNonce(), data));
        Assert.IsNull(SecureHttpBody.OpenResponse(secret, "/create-race", nonce, 200, data));
        data[0] ^= 1;
        Assert.IsNull(SecureHttpBody.OpenRequest(secret, "/create-race", nonce, data));
    }
}
