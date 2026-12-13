using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

[TightPackable]
[PacketClientToServer(22)]
public partial struct C2S_CollisionReport : IPacketClientToServer<C2S_CollisionReport>
{
    [TightPackOrder(0)] public Guid PlayerId;
    [TightPackOrder(1)] public Guid OtherId;
    [TightPackOrder(2)] public ulong Sequence;
    [TightPackOrder(3)] public long ServerTimeMs;
    [TightPackOrder(4)] public uint Tick;
    [TightPackOrder(5)] public uint OtherTick;
    [TightPackOrder(6)] public ulong Generation;
    [TightPackOrder(7)] public ulong OtherGeneration;
    [TightPackOrder(8)] public ulong Reset;
    [TightPackOrder(9)] public ulong OtherReset;
    [TightPackOrder(10)] public bool LocalDominant;
}
