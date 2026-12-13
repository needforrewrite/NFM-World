using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

[TightPackable]
[PacketServerToClient(-25)]
public partial struct S2C_CollisionResolution : IPacketServerToClient<S2C_CollisionResolution>
{
    [TightPackOrder(0)] public ulong EncounterId;
    [TightPackOrder(1)] public Guid PlayerId;
    [TightPackOrder(2)] public Guid OtherId;
    [TightPackOrder(3)] public ulong Generation;
    [TightPackOrder(4)] public ulong OtherGeneration;
    [TightPackOrder(5)] public ulong Reset;
    [TightPackOrder(6)] public ulong OtherReset;
    [TightPackOrder(7)] public long ServerTimeMs;

    // Nonzero acknowledges an impact already applied by this owner.
    [TightPackOrder(8)] public ulong MatchedSequence;
    [TightPackOrder(9)] public CarFrame LocalFrame;
    [TightPackOrder(10)] public CarFrame OtherFrame;
    [TightPackOrder(11)] public bool LocalDominant;
    [TightPackOrder(12)] public bool HasImpactFrames;
}
