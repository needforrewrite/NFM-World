using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.S2C;

[TightPackable]
[PacketServerToClient(-26)]
public partial struct S2C_VoiceFrame : IPacketServerToClient<S2C_VoiceFrame>
{
    [TightPackOrder(0)] public Guid SpeakerId { get; set; }
    [TightPackOrder(1)] public ushort Sequence { get; set; }
    [TightPackOrder(2)] public required byte[] Opus { get; set; }
}
