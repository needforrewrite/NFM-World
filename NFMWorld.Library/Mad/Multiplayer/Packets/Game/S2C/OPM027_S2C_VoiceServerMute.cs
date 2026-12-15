using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

[TightPackable]
[PacketServerToClient(-27)]
public partial struct S2C_VoiceServerMute : IPacketServerToClient<S2C_VoiceServerMute>
{
    [TightPackOrder(0)] public bool Muted { get; set; }
}
