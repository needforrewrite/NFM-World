using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

/// <summary>Client → Lobby: gives a bot in the sender's own open game another car.</summary>
[TightPackable]
[PacketClientToServer(27)]
public partial struct C2S_SetBotCar : IPacketClientToServer<C2S_SetBotCar>
{
    [TightPackOrder(0)] public required uint SessionId { get; set; }
    [TightPackOrder(1)] public required Guid BotId { get; set; }
    [TightPackOrder(2)] public required string CarName { get; set; }
}
