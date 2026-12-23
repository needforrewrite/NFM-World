using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

/// <summary>Answers <see cref="S2C.S2C_HandshakeChallenge"/>. Every other field is covered by the proof.</summary>
[TightPackable]
[PacketClientToServer(Protocol.HandshakeResponseOpcode)]
public partial struct C2S_HandshakeResponse : IPacketClientToServer<C2S_HandshakeResponse>
{
    [TightPackOrder(0)] public required string BuildId { get; set; }
    [TightPackOrder(1)] public required byte[] ClientNonce { get; set; }
    [TightPackOrder(2)] public required ushort Flags { get; set; }

    /// <summary>Names the join token mixed into the traffic key; empty where the link is already TLS.</summary>
    [TightPackOrder(3)]
    public required byte[] TransportKeyId { get; set; }

    [TightPackOrder(4)] public required byte[] Proof { get; set; }
}
