using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

/// <summary>Periodic check on a secured connection, answered by <see cref="C2S.C2S_GuardHeartbeat"/>.</summary>
[TightPackable]
[PacketServerToClient(Protocol.GuardChallengeOpcode)]
public partial struct S2C_GuardChallenge : IPacketServerToClient<S2C_GuardChallenge>
{
    [TightPackOrder(0)] public required byte[] Nonce { get; set; }
}
