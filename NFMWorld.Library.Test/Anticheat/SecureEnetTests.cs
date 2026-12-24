using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorld.Library.Test.Anticheat;

/// <summary>The same protection on the real UDP transport the desktop races on.</summary>
[TestClass]
public class SecureEnetTests
{
    private static ushort FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        return (ushort)((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(20);

        return condition();
    }

    [TestMethod]
    public async Task Race_BothDeliveryChannels_RoundTripThroughEncryption()
    {
        ENet.Library.Initialize();
        var token = Guid.NewGuid();
        var port = FreePort();
        var received = new ConcurrentQueue<IPacketClientToServer>();
        var server = new ENetMultiplayerServerTransport(port)
        {
            Guard = new FakeGuard(),
            JoinTokenById = id => id.AsSpan().SequenceEqual(SecureChannel.TokenId(token)) ? token : null
        };
        server.PacketReceived += (_, e) => received.Enqueue(e.Packet);
        server.Start();
        var client = new ENetMultiplayerClientTransport("127.0.0.1", port, new TransportSecurity(true, token, new FakeGuard()));

        try
        {
            Assert.IsTrue(await Until(() => client.HandshakeAccepted), client.FatalError ?? "no answer");
            Assert.IsTrue(client.IsSecured);

            client.SendPacketToServer(new C2S_RaceLoaded { JoinToken = token });
            for (var i = 0; i < 20; i++)
                client.SendPacketToServer(new C2S_ClockSyncRequest { ClientMonotonicMs = i, Sequence = (uint)i }, false);
            Assert.IsTrue(
                await Until(() => received.OfType<C2S_RaceLoaded>().Any() && received.OfType<C2S_ClockSyncRequest>().Any())
            );

            var packets = new List<object>();
            server.BroadcastPacket(new S2C_RaceCanStart());
            Assert.IsTrue(
                await Until(() =>
                    {
                        packets.AddRange(client.GetNewPackets());

                        return packets.OfType<S2C_RaceCanStart>().Any();
                    }
                )
            );
            Assert.IsNull(client.FatalError);
        }
        finally
        {
            client.Stop();
            server.Stop();
        }
    }

    [TestMethod]
    public async Task Race_UnverifiedServer_IsRefusedWhenTheLobbyWasVerified()
    {
        ENet.Library.Initialize();
        var port = FreePort();
        var server = new ENetMultiplayerServerTransport(port);
        server.Start();
        var client = new ENetMultiplayerClientTransport(
            "127.0.0.1",
            port,
            new TransportSecurity(true, Guid.NewGuid(), new FakeGuard())
        );

        try
        {
            Assert.IsTrue(await Until(() => client.FatalError is not null));
            Assert.AreEqual(BaseMultiplayerClientTransport.UnprovenServer, client.FatalError);
            await Task.Delay(300);
            Assert.IsFalse(client.IsReconnecting);
        }
        finally
        {
            client.Stop();
            server.Stop();
        }
    }
}
