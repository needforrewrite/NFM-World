using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

[TightPackable]
[PacketServerToClient(-3)]
public partial struct S2C_PlayerState : IPacketServerToClient<S2C_PlayerState>
{
    [TightPackOrder(0)] public required Guid PlayerId { get; set; }
    [TightPackOrder(1)] public required PlayerState State;

    [TightPackOrder(2)] private ulong _currentTimeInMs;

    [TightPackIgnore]
    public DateTimeOffset CurrentServerTime
    {
        readonly get => DateTimeOffset.FromUnixTimeMilliseconds((long)_currentTimeInMs);
        set => _currentTimeInMs = (ulong)value.ToUnixTimeMilliseconds();
    }

    [TightPackOrder(3)] public long SenderCaptureMonotonicMs { get; set; }
    [TightPackOrder(4)] public long SenderCaptureServerTimeMs { get; set; }
    [TightPackOrder(5)] public ulong SenderStreamGeneration { get; set; }
    [TightPackOrder(6)] public ulong StreamGeneration { get; set; }
    [TightPackOrder(7)] public long ServerRelayMonotonicMs { get; set; }
    [TightPackOrder(8)] public ulong SenderResetSequence { get; set; }
}
