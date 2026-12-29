using NFMWorld.Gameplay;

namespace NFMWorld.Discord;

/// <summary>
/// The invite the player accepted in Discord, kept until the lobby can act on it: the game may still be
/// starting, signed out or in a race. Game thread only.
/// </summary>
internal static class DiscordInvites
{
    private const long LifetimeMs = 5 * 60_000;

    private static DiscordInvite? _pending;
    private static long _expiresAt;
    private static bool _openedLobby;

    public static void Accept(string secret)
    {
        if (!DiscordInvite.TryParse(secret, out var invite))
            return;

        if (!invite.Host.Equals(LobbyEndpoint.Host, StringComparison.OrdinalIgnoreCase))
        {
            Notify("That game is on a different server.");

            return;
        }

        _pending = invite;
        _expiresAt = System.Environment.TickCount64 + LifetimeMs;
        _openedLobby = false;

        if (GameSparker.CurrentPhase is not (MainMenuPhase or LobbyPhase))
            Notify("Return to the lobby or the main menu to join.");
    }

    /// <summary>True once per invite, for the main menu to open the lobby.</summary>
    public static bool TakeLobbyRequest()
    {
        if (Current is null || _openedLobby)
            return false;

        _openedLobby = true;

        return true;
    }

    public static DiscordInvite? Take()
    {
        var invite = Current;
        _pending = null;

        return invite;
    }

    public static void Notify(string message)
        => GameSparker.UiRenderer?.Notifications.Show(typeof(DiscordInvites), "Game invite", message, key: "discord-invite");

    private static DiscordInvite? Current => System.Environment.TickCount64 < _expiresAt ? _pending : null;
}
