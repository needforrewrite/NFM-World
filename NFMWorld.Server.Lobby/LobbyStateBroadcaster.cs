using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Builds and broadcasts <see cref="S2C_LobbyState"/> snapshots to all connected clients.
/// </summary>
public class LobbyStateBroadcaster(
    IMultiplayerServerTransport transport,
    PlayerRegistry players,
    SessionManager sessions
)
{
    /// <summary>Broadcasts a full lobby state snapshot to every connected client.</summary>
    public void BroadcastToAll(IDictionary<string, string>? archiveReplacements = null)
    {
        foreach (var (clientIndex, player) in players.All)
        {
            if (!player.IsAuthenticated || player.AccountId <= 0)
                continue;

            var packet = BuildSnapshot(player.Id);
            if (!player.IsInGame)
                packet.ArchiveReplacements = archiveReplacements;
            transport.SendPacketToClient(clientIndex, packet);
        }
    }

    /// <summary>Builds a <see cref="S2C_LobbyState"/> for a specific client.</summary>
    public S2C_LobbyState BuildSnapshot(Guid playerId)
    {
        var accountId = players.Get(playerId)?.AccountId ?? 0;
        var playerList = new List<ServerSidePlayerInfo>();

        foreach (var (id, client) in players.All)
        {
            // A connection that has not authenticated yet is not a player: listing it showed
            // the registry's placeholder name until the handshake finished.

            if (!client.IsAuthenticated || client.AccountId <= 0)
                continue;

            playerList.Add(
                new ServerSidePlayerInfo
                {
                    Id = client.Id,
                    PlayerName = client.Name,
                    CarName = client.Vehicle,
                    Color = client.Color,
                    CarColors = client.CarColors,
                    Wheels = client.Wheels,
                    Cosmetics = client.Cosmetics,
                    Role = client.Role
                }
            );
        }

        return new S2C_LobbyState
        {
            ClientId = playerId,
            Players = playerList,
            ActiveSessions = sessions.SnapshotSessions(accountId)
        };
    }
}
