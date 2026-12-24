using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

/// <summary>Asks a client that declared a matching version to prove it is an official build.</summary>
[TightPackable]
[PacketServerToClient(Protocol.HandshakeChallengeOpcode)]
public partial struct S2C_HandshakeChallenge : IPacketServerToClient<S2C_HandshakeChallenge>
{
    /// <summary>32 random bytes; a repeated handshake gets the same ones.</summary>
    [TightPackOrder(0)]
    public required byte[] ServerNonce { get; set; }
}
