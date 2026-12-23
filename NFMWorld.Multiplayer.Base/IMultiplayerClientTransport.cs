using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

public interface IMultiplayerClientTransport
{
    ClientState State { get; }
    IPacketServerToClient[] GetNewPackets();
    void SendPacketToServer<T>(T packet, bool reliable = true) where T : IPacketClientToServer<T>;

    /// <summary>
    /// Relays a WebRTC offer through the lobby connection and awaits its answer, correlated by
    /// request id. Only the lobby transport can do this; a race transport reports it unsupported.
    /// </summary>
    Task<S2C_WebRtcAnswer> SendWebRtcOfferAsync(
        C2S_WebRtcOffer offer,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    )
        => Task.FromException<S2C_WebRtcAnswer>(new NotSupportedException("This transport cannot relay WebRTC signaling through a lobby."));

    void Stop();

    bool HandshakeAccepted => true;
    int? ServerProtocolVersion => null;

    /// <summary>
    /// Set when the server refused this build's version. Reconnecting repeats the refusal, so a
    /// transport stops retrying once it is set.
    /// </summary>
    string? HandshakeError => null;

    /// <summary>True once the server checked this build with the guard module and accepted it.</summary>
    bool IsSecured => false;

    /// <summary>
    /// Why the connection was stopped for good: a failed anti-cheat check or traffic that could not be
    /// verified. The caller leaves the race or lobby and shows it.
    /// </summary>
    string? FatalError => null;

    /// <summary>
    /// Declares this build's wire version again. Only useful for retrying a handshake the server
    /// never answered; a transport sends one on connect by itself.
    /// </summary>
    void SendHandshake()
    {
    }

    /// <summary>
    /// True while the transport is trying to restore a dropped connection on its own.
    /// A transport that never retries simply reports <see cref="ClientState.Disconnected"/>.
    /// </summary>
    bool IsReconnecting => false;

    /// <summary>
    /// True once reconnection has given up. Distinct from disconnected: the player has to act.
    /// </summary>
    bool ReconnectFailed => false;

    /// <summary>Raised after a reconnection succeeded, so the caller can re-send its handshake.</summary>
    event Action? Reconnected
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Disables automatic reconnection. The caller uses this when the server evicted it for a
    /// reason a retry would only repeat, such as a refused token.
    /// </summary>
    void StopReconnecting()
    {
    }
}
