using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Tracks connected players: identity (name/vehicle/color), connection state,
/// session membership, and in-game status.
/// </summary>
public class PlayerRegistry
{
    private readonly Dictionary<uint, ClientInfo> _clients = new();
    private readonly Dictionary<Guid, ClientInfo> _clientsById = new();
    private readonly Lock _lock = new();

    public ClientInfo? Get(Guid id)
    {
        lock (_lock)
        {
            _clientsById.TryGetValue(id, out var client);

            return client;
        }
    }

    public ClientInfo GetOrAdd(uint clientIndex, ClientState state = ClientState.Connecting)
    {
        lock (_lock)
        {
            if (!_clients.TryGetValue(clientIndex, out var client))
            {
                client = new ClientInfo
                {
                    ClientIndex = clientIndex,
                    Id = Guid.NewGuid(),
                    State = state,
                };
                _clients[clientIndex] = client;
                _clientsById[client.Id] = client;
            }

            return client;
        }
    }

    public ClientInfo? Get(uint clientIndex)
    {
        lock (_lock)
        {
            _clients.TryGetValue(clientIndex, out var client);

            return client;
        }
    }

    public bool TryRemove(uint clientIndex, out ClientInfo? client)
    {
        lock (_lock)
        {
            if (_clients.Remove(clientIndex, out client))
            {
                _clientsById.Remove(client.Id);

                return true;
            }

            return false;
        }
    }

    public IEnumerable<KeyValuePair<uint, ClientInfo>> All
    {
        get
        {
            lock (_lock)
            {
                return _clients.ToArray();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _clients.Count;
            }
        }
    }

    /// <summary>
    /// Inner types must match the original GameOrchestrator inner classes
    /// for binary compatibility with live sessions.
    /// </summary>
    public class ClientInfo
    {
        public uint ClientIndex { get; set; }
        public Guid Id { get; set; }
        public ClientState State { get; set; }

        /// <summary>Empty until the archive authenticates the client.</summary>
        public string Name { get; set; } = "";

        /// <summary>Archive account id, or 0 before authentication.</summary>
        public int AccountId { get; set; }

        /// <summary>True only after the archive validates the account token.</summary>
        public bool IsAuthenticated { get; set; }

        /// <summary>The last token presented, so a reconnect loop cannot re-verify it every tick.</summary>
        public string? PresentedToken { get; set; }

        public string Vehicle { get; set; } = "nfmm/radicalone";
        public Color3 Color { get; set; }
        public Color3?[]? CarColors { get; set; }
        public NFMWorldLibrary.Util.WheelAppearance? Wheels { get; set; }

        /// <summary>What may be relayed: <see cref="RequestedCosmetics"/> restricted to <see cref="Entitlements"/>.</summary>
        public NFMWorldLibrary.Util.CarCosmetics? Cosmetics { get; set; }
        public NFMWorldLibrary.Util.CarCosmetics? RequestedCosmetics { get; set; }
        public NFMWorldLibrary.Cosmetics.CosmeticItem[] Entitlements { get; set; } = [];
        public long EntitlementsExpireAt { get; set; }
        public Task? EntitlementsFetch { get; set; }
        public Lock EntitlementsLock { get; } = new();
        public (byte PlayerIndex, uint SessionIndex)? InSession { get; set; }
        public bool IsInGame { get; set; }

        public UserRole Role { get; set; }
        public int ModerationRevision { get; set; }
        public DateTimeOffset? KickedUntil { get; set; }
        public bool Muted { get; set; }
        public DateTimeOffset? MutedUntil { get; set; }
        public bool Banned { get; set; }
        public DateTimeOffset? BannedUntil { get; set; }
        public string? BanReason { get; set; }
        public string? MuteReason { get; set; }
        public DateTimeOffset LastModerationPoll { get; set; }
    }
}
