using TightPack;

namespace NFMWorldLibrary.Multiplayer.Packets.C2S;

/// <summary>Client → Lobby: puts the sender, or a bot in the sender's own game, on a team.</summary>
[TightPackable]
[PacketClientToServer(24)]
public partial struct C2S_SetTeam : IPacketClientToServer<C2S_SetTeam>
{
    [TightPackOrder(0)] public required uint SessionId { get; set; }
    [TightPackOrder(1)] public required Guid PlayerId { get; set; }
    [TightPackOrder(2)] public required byte Team { get; set; }
}
