using System.Net;
using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Gameplay;

/// <summary>
/// Opens the lobby phase. Shared by the menu and the connect command so transport
/// initialisation exists in one place, and so the browser build opens the same lobby
/// over its WebSocket transport as the desktop does.
/// </summary>
public static class LobbyConnection
{
    /// <summary>
    /// Joins the build's configured lobby. <c>connect</c> calls the overload with the host and
    /// scheme to reach a different one.
    /// </summary>
    public static bool TryOpen(out string error)
        => TryOpen(LobbyEndpoint.Host, LobbyEndpoint.Port, LobbyEndpoint.Insecure, out error);

    /// <summary>Loopback is the only host assumed to speak plain <c>ws://</c>.</summary>
    public static bool IsLocal(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
           || IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);

    public static bool TryOpen(string host, ushort port, bool insecure, out string error)
    {
        if (!GameSparker.AccountManager.LoggedIn)
        {
            if (GameSparker.CurrentPhase is MainMenuPhase menu)
            {
                menu.RequireLobbySignIn(host, port, insecure);
                error = "";

                return true;
            }

            error = "Sign in from the main menu before opening multiplayer.";

            return false;
        }

        // ENet is a native UDP transport the browser cannot host; there the race joins the
        // Game Master over WebRTC instead (see LobbyPhase.StartRaceCore).
        if (!OperatingSystem.IsBrowser())
            ENetMultiplayer.Init();
        // The release lobby always verifies its clients, so an official build does not accept one that does not ask.
        var security = new TransportSecurity(AnticheatRuntime.IsOfficialBuild && LobbyEndpoint.IsRelease(host));
        GameSparker.PushPhase(new LobbyPhase(new WebSocketMultiplayerClientTransport(host, port, insecure, security), host));
        error = "";

        return true;
    }
}
