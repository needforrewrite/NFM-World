using System.Globalization;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorld.Discord;

/// <summary>
/// The join secret Discord passes from the inviting player's game to the invited one. It only names a game:
/// the lobby still decides who may join, and a client never connects to the host it finds here.
/// </summary>
/// <param name="Inviter">The inviter's lobby ID. Session IDs restart with the lobby, so an old invite could
/// otherwise lead to somebody else's game.</param>
public readonly record struct DiscordInvite(string Host, uint SessionId, Guid Inviter)
{
    private const string Prefix = "nfmw1";

    public string ToSecret()
        => string.Create(CultureInfo.InvariantCulture, $"{Prefix}|{Host}|{SessionId}|{Inviter:N}");

    public static bool TryParse(string? secret, out DiscordInvite invite)
    {
        invite = default;

        if (secret?.Split('|') is not [Prefix, { Length: > 0 } host, var session, var inviter]
            || !uint.TryParse(session, NumberStyles.None, CultureInfo.InvariantCulture, out var sessionId)
            || !Guid.TryParseExact(inviter, "N", out var inviterId))
            return false;

        invite = new DiscordInvite(host, sessionId, inviterId);

        return true;
    }

    /// <summary>The game, while it still waits for players, has room and holds the inviter.</summary>
    public S2C_LobbyState.GameSession? FindOpenSession(IEnumerable<S2C_LobbyState.GameSession> sessions)
    {
        foreach (var session in sessions)
            if (session.Id == SessionId
                && session.State == SessionState.NotStarted
                && session.PlayerCount < session.MaxPlayers
                && session.Players.Values.Contains(Inviter))
                return session;

        return null;
    }
}
