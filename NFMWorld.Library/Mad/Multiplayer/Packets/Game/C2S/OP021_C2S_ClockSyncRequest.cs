using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

// Client half of a monotonic clock-sync exchange with the Game Master (see ClockOffsetEstimator).
[TightPackable]
[PacketClientToServer(21)]
public partial struct C2S_ClockSyncRequest : IPacketClientToServer<C2S_ClockSyncRequest>
{
    [TightPackOrder(0)] public long ClientMonotonicMs { get; set; }
    [TightPackOrder(1)] public uint Sequence { get; set; }
}
