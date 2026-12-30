using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

// Presents the ENet server transport and the WebRTC server transport as one
// IMultiplayerServerTransport. Every underlying connection (ENet peer id or WebRTC peer
// index) is remapped to a fresh id from a single counter, so an ENet index can never
// collide with a browser index inside RaceOrchestrator, whichever transport a racer
// arrived on. Sends are routed back by the same mapping; an unknown id drops silently,
// mirroring the ENet transport's behaviour for a peer that has already gone.
public sealed class MixedMultiplayerServerTransport : IMultiplayerServerTransport, IDisposable
{
    private readonly ENetMultiplayerServerTransport _enet;
    private readonly WebRtcServerTransport? _webrtc;
    private readonly object _gate = new();
    private readonly Dictionary<uint, uint> _enetToMapped = new();
    private readonly Dictionary<uint, uint> _mappedToEnet = new();
    private readonly Dictionary<uint, uint> _webrtcToMapped = new();
    private readonly Dictionary<uint, uint> _mappedToWebrtc = new();
    private uint _nextId;

    public event EventHandler<(uint ClientIndex, IPacketClientToServer Packet)>? PacketReceived;
    public event EventHandler<uint>? ClientConnecting;
    public event EventHandler<uint>? ClientConnected;
    public event EventHandler<uint>? ClientDisconnected;
    public event Action<uint, GuardFlags>? GuardReported;

    public MixedMultiplayerServerTransport(ENetMultiplayerServerTransport enet, WebRtcServerTransport? webrtc)
    {
        ArgumentNullException.ThrowIfNull(enet);
        _enet = enet;
        _webrtc = webrtc;

        _enet.ClientConnecting += OnEnetConnecting;
        _enet.ClientConnected += OnEnetConnected;
        _enet.ClientDisconnected += OnEnetDisconnected;
        _enet.PacketReceived += OnEnetPacketReceived;
        _enet.GuardReported += OnEnetGuardReported;

        if (_webrtc is not null)
        {
            _webrtc.ClientConnecting += OnWebrtcConnecting;
            _webrtc.ClientConnected += OnWebrtcConnected;
            _webrtc.ClientDisconnected += OnWebrtcDisconnected;
            _webrtc.PacketReceived += OnWebrtcPacketReceived;
            _webrtc.GuardReported += OnWebrtcGuardReported;
        }
    }

    public IReadOnlyCollection<uint> Connections
    {
        get
        {
            var connections = new List<uint>();

            lock (_gate)
            {
                foreach (var raw in _enet.Connections)
                {
                    if (_enetToMapped.TryGetValue(raw, out var mapped))
                        connections.Add(mapped);
                }

                if (_webrtc is not null)
                {
                    foreach (var raw in _webrtc.Connections)
                    {
                        if (_webrtcToMapped.TryGetValue(raw, out var mapped))
                            connections.Add(mapped);
                    }
                }
            }

            return connections;
        }
    }

    public PlayerDepartureReason GetDisconnectReason(uint clientIndex)
    {
        lock (_gate)
        {
            if (_mappedToEnet.TryGetValue(clientIndex, out var enetId))
                return _enet.GetDisconnectReason(enetId);
            if (_mappedToWebrtc.TryGetValue(clientIndex, out var webrtcId))
                return _webrtc!.GetDisconnectReason(webrtcId);
        }

        return PlayerDepartureReason.Disconnected;
    }

    public void SendPacketToClient<T>(uint clientIndex, T packet, bool reliable = true)
        where T : IPacketServerToClient<T>
    {
        Route route;
        uint rawId;

        lock (_gate)
        {
            if (_mappedToEnet.TryGetValue(clientIndex, out var enetId))
            {
                route = Route.Enet;
                rawId = enetId;
            }
            else if (_mappedToWebrtc.TryGetValue(clientIndex, out var webrtcId))
            {
                route = Route.Webrtc;
                rawId = webrtcId;
            }
            else
            {
                return;
            }
        }

        if (route == Route.Enet)
            _enet.SendPacketToClient(rawId, packet, reliable);
        else
            _webrtc!.SendPacketToClient(rawId, packet, reliable);
    }

    public void SendPacketToClients<T>(ReadOnlySpan<uint> clientIndices, T packet, bool reliable = true)
        where T : IPacketServerToClient<T>
    {
        List<uint> enetIds;
        List<uint> webrtcIds;

        lock (_gate)
        {
            enetIds = new List<uint>();
            webrtcIds = new List<uint>();

            foreach (var clientIndex in clientIndices)
            {
                if (_mappedToEnet.TryGetValue(clientIndex, out var enetId))
                    enetIds.Add(enetId);
                else if (_mappedToWebrtc.TryGetValue(clientIndex, out var webrtcId))
                    webrtcIds.Add(webrtcId);
            }
        }

        if (enetIds.Count > 0)
            _enet.SendPacketToClients(enetIds.ToArray(), packet, reliable);
        if (webrtcIds.Count > 0)
            _webrtc!.SendPacketToClients(webrtcIds.ToArray(), packet, reliable);
    }

    public void BroadcastPacket<T>(T packet, bool reliable = true)
        where T : IPacketServerToClient<T>
        => SendPacketToClients(Connections.ToArray(), packet, reliable);

    public void DisconnectClient(uint clientIndex)
    {
        Route route;
        uint rawId;

        lock (_gate)
        {
            if (_mappedToEnet.TryGetValue(clientIndex, out var enetId))
            {
                route = Route.Enet;
                rawId = enetId;
            }
            else if (_mappedToWebrtc.TryGetValue(clientIndex, out var webrtcId))
            {
                route = Route.Webrtc;
                rawId = webrtcId;
            }
            else
            {
                return;
            }
        }

        if (route == Route.Enet)
            _enet.DisconnectClient(rawId);
        else
            _webrtc!.DisconnectClient(rawId);
    }

    public void Start()
    {
        _enet.Start();
        _webrtc?.Start();
    }

    public void Stop()
    {
        _enet.Stop();
        _webrtc?.Stop();
    }

    public void Dispose()
    {
        _enet.ClientConnecting -= OnEnetConnecting;
        _enet.ClientConnected -= OnEnetConnected;
        _enet.ClientDisconnected -= OnEnetDisconnected;
        _enet.PacketReceived -= OnEnetPacketReceived;
        _enet.GuardReported -= OnEnetGuardReported;

        if (_webrtc is not null)
        {
            _webrtc.ClientConnecting -= OnWebrtcConnecting;
            _webrtc.ClientConnected -= OnWebrtcConnected;
            _webrtc.ClientDisconnected -= OnWebrtcDisconnected;
            _webrtc.PacketReceived -= OnWebrtcPacketReceived;
            _webrtc.GuardReported -= OnWebrtcGuardReported;
            _webrtc.Dispose();
        }
    }

    private enum Route
    {
        Enet,
        Webrtc,
    }

    private uint MapEnet(uint rawId)
    {
        lock (_gate)
        {
            if (_enetToMapped.TryGetValue(rawId, out var mapped))
                return mapped;
            mapped = ++_nextId;
            _enetToMapped[rawId] = mapped;
            _mappedToEnet[mapped] = rawId;

            return mapped;
        }
    }

    private uint MapWebrtc(uint rawId)
    {
        lock (_gate)
        {
            if (_webrtcToMapped.TryGetValue(rawId, out var mapped))
                return mapped;
            mapped = ++_nextId;
            _webrtcToMapped[rawId] = mapped;
            _mappedToWebrtc[mapped] = rawId;

            return mapped;
        }
    }

    private void OnEnetConnecting(object? sender, uint rawId) => ClientConnecting?.Invoke(this, MapEnet(rawId));

    private void OnEnetConnected(object? sender, uint rawId) => ClientConnected?.Invoke(this, MapEnet(rawId));

    private void OnEnetDisconnected(object? sender, uint rawId)
    {
        uint mapped;

        lock (_gate)
        {
            if (!_enetToMapped.TryGetValue(rawId, out mapped))
                return;
        }

        // Fire before removing the mapping: subscribers ask for the disconnect reason by
        // mapped id while handling the event.
        try
        {
            ClientDisconnected?.Invoke(this, mapped);
        }
        finally
        {
            lock (_gate)
            {
                _enetToMapped.Remove(rawId);
                _mappedToEnet.Remove(mapped);
            }
        }
    }

    private void OnEnetPacketReceived(object? sender, (uint ClientIndex, IPacketClientToServer Packet) e)
        => PacketReceived?.Invoke(this, (MapEnet(e.ClientIndex), e.Packet));

    private void OnEnetGuardReported(uint rawId, GuardFlags flags) => GuardReported?.Invoke(MapEnet(rawId), flags);

    private void OnWebrtcGuardReported(uint rawId, GuardFlags flags) => GuardReported?.Invoke(MapWebrtc(rawId), flags);

    private void OnWebrtcConnecting(object? sender, uint rawId) => ClientConnecting?.Invoke(this, MapWebrtc(rawId));

    private void OnWebrtcConnected(object? sender, uint rawId) => ClientConnected?.Invoke(this, MapWebrtc(rawId));

    private void OnWebrtcDisconnected(object? sender, uint rawId)
    {
        uint mapped;

        lock (_gate)
        {
            if (!_webrtcToMapped.TryGetValue(rawId, out mapped))
                return;
        }

        try
        {
            ClientDisconnected?.Invoke(this, mapped);
        }
        finally
        {
            lock (_gate)
            {
                _webrtcToMapped.Remove(rawId);
                _mappedToWebrtc.Remove(mapped);
            }
        }
    }

    private void OnWebrtcPacketReceived(object? sender, (uint ClientIndex, IPacketClientToServer Packet) e)
        => PacketReceived?.Invoke(this, (MapWebrtc(e.ClientIndex), e.Packet));
}
