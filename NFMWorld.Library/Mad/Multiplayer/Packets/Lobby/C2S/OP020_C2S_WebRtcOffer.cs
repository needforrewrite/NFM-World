using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

/// Lobby-relayed WebRTC offer: browser to lobby, then lobby to the selected GM over signed HTTP.
[TightPackable]
[PacketClientToServer(20)]
public partial struct C2S_WebRtcOffer : IPacketClientToServer<C2S_WebRtcOffer>
{
    [TightPackOrder(0)] public required Guid RequestId { get; set; }
    [TightPackOrder(1)] public required uint SessionId { get; set; }
    [TightPackOrder(2)] public required Guid JoinToken { get; set; }
    [TightPackOrder(3)] public required string Sdp { get; set; }
}
