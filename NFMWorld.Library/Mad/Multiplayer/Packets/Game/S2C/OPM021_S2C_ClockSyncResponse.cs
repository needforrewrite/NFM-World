using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

// Server half of a monotonic clock-sync exchange: echoes the client send time with GM receive/send times.
[TightPackable]
[PacketServerToClient(-24)]
public partial struct S2C_ClockSyncResponse : IPacketServerToClient<S2C_ClockSyncResponse>
{
    [TightPackOrder(0)] public uint Sequence { get; set; }
    [TightPackOrder(1)] public long ClientMonotonicMs { get; set; }
    [TightPackOrder(2)] public long ServerReceiveMonotonicMs { get; set; }
    [TightPackOrder(3)] public long ServerSendMonotonicMs { get; set; }
}
