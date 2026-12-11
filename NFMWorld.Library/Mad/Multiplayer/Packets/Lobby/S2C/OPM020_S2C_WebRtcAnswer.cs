using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

/// Answer (or correlated error) for one relayed WebRTC offer, sent lobby to browser only.
[TightPackable]
[PacketServerToClient(-23)]
public partial struct S2C_WebRtcAnswer : IPacketServerToClient<S2C_WebRtcAnswer>
{
    [TightPackOrder(0)] public required Guid RequestId { get; set; }
    [TightPackOrder(1)] public string? Sdp { get; set; }
    [TightPackOrder(2)] public string? Error { get; set; }
}
