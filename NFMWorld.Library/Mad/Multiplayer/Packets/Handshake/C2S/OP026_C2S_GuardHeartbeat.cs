using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

[TightPackable]
[PacketClientToServer(Protocol.GuardHeartbeatOpcode)]
public partial struct C2S_GuardHeartbeat : IPacketClientToServer<C2S_GuardHeartbeat>
{
    [TightPackOrder(0)] public required byte[] Nonce { get; set; }
    [TightPackOrder(1)] public required ushort Flags { get; set; }

    /// <summary>The client's own clock, which the server compares with real time.</summary>
    [TightPackOrder(2)]
    public required long ClientMs { get; set; }

    [TightPackOrder(3)] public required byte[] Proof { get; set; }
}
