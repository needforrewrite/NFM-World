using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

[TightPackable]
[PacketClientToServer(23)]
public partial struct C2S_VoiceFrame : IPacketClientToServer<C2S_VoiceFrame>
{
    [TightPackOrder(0)] public ushort Sequence { get; set; }
    [TightPackOrder(1)] public required byte[] Opus { get; set; }
}
