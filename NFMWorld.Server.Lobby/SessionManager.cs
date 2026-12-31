using System.Collections.Concurrent;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Manages game sessions: create, join, leave, player-ready tracking, and timeout.
/// </summary>
public class SessionManager(IMultiplayerServerTransport transport, PlayerRegistry players)
{
    private readonly ConcurrentDictionary<uint, GameSession> _sessions = new();
    private uint _maxSessionId;
    private readonly IMultiplayerServerTransport _transport = transport;
    private readonly Lock _lock = new();

    public IEnumerable<KeyValuePair<uint, GameSession>> All => _sessions;

    internal S2C_LobbyState.GameSession[] SnapshotSessions(int accountId)
    {
        lock (_lock)
        {
            return [.. _sessions.Values.Select(session => new S2C_LobbyState.GameSession
            {
                Id = session.Id,
                CreatorId = session.CreatorId,
                CreatorName = session.CreatorName,
                StageName = session.StageName,
                MaxPlayers = session.MaxPlayers,
                Players = new Dictionary<byte, Guid>(session.Players),
                State = session.State,
                Gamemode = session.Gamemode,
                GamemodeParameters = new Dictionary<string, string>(session.GamemodeParameters),
                Bots = new Dictionary<byte, ServerSidePlayerInfo>(session.Bots),
                FinalStandings = [.. session.FinalStandings],
                ClosesAtUnixMs = session.ClosesAtUnixMs,
                RequiresInvite = session.RemovedAccounts.ContainsKey(accountId),
                ReadyPlayers = [.. session.ReadyPlayers],
                ReadyRevision = session.ReadyRevision,
                GamemodeName = session.GamemodeInfo.Name,
                MinPlayers = (byte)session.GamemodeInfo.MinPlayers,
                Teams = (byte)session.GamemodeInfo.Teams,
                SlotTeams = new Dictionary<byte, byte>(session.SlotTeams)
            })];
        }
    }

    public GameSession? Get(uint sessionId)
    {
        _sessions.TryGetValue(sessionId, out var session);

        return session;
    }

    internal string[] ArchiveSelections()
    {
        lock (_lock)
        {
            var open = _sessions.Values.Where(session => session.State == SessionState.NotStarted).ToArray();

            return [.. players.All.Select(entry => entry.Value)
                .Where(player => player.IsAuthenticated && !player.IsInGame).Select(player => player.Vehicle)
                .Concat(open.Select(session => session.StageName))
                .Concat(open.SelectMany(session => session.Bots.Values.Select(bot => bot.CarName)))
                .Where(MultiplayerContentPolicy.IsCanonicalArchiveId).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
    }

    internal Dictionary<string, string> ApplyArchiveReplacements(IReadOnlyDictionary<string, string> replacements)
    {
        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changedSessions = new HashSet<GameSession>();

        string Replace(string identity)
        {
            if (!replacements.TryGetValue(identity, out var latest))
                return identity;

            applied[identity] = latest;

            return latest;
        }

        lock (_lock)
        {
            foreach (var (_, player) in players.All)
            {
                if (!player.IsAuthenticated || player.IsInGame)
                    continue;

                var latest = Replace(player.Vehicle);

                if (latest == player.Vehicle)
                    continue;

                player.Vehicle = latest;
                if (player.InSession is { } membership
                    && _sessions.TryGetValue(membership.SessionIndex, out var session)
                    && session.State == SessionState.NotStarted)
                    changedSessions.Add(session);
            }

            foreach (var session in _sessions.Values.Where(session => session.State == SessionState.NotStarted))
            {
                var stage = Replace(session.StageName);

                if (stage == session.StageName && !session.Bots.Values.Any(bot => replacements.ContainsKey(bot.CarName)))
                    continue;

                session.StageName = stage;
                session.Bots = session.Bots.ToDictionary(
                    bot => bot.Key,
                    bot => bot.Value with { CarName = Replace(bot.Value.CarName) }
                );
                changedSessions.Add(session);
            }

            foreach (var session in changedSessions)
            {
                session.ReadyPlayers.Clear();
                session.ReadyRevision++;
            }
        }

        return applied;
    }

    /// <summary>Creates a new session. Returns the created session.</summary>
    /// <param name="bots">
    /// Bots that reserve lobby slots alongside the creator.
    /// </param>
    /// <param name="gamemodeInfo">Required for an archive gamemode, whose attributes the caller downloaded.</param>
    public GameSession? CreateSession(
        uint creatorclientIndex,
        string stageName,
        byte maxPlayers,
        string gamemode,
        Dictionary<string, string>? gamemodeParameters = null,
        int bots = 0,
        GamemodeInfo? gamemodeInfo = null
    )
    {
        var creator = players.Get(creatorclientIndex);

        if (creator is null || !MultiplayerContentPolicy.IsAcceptedGamemode(gamemode))
            return null;

        if (gamemodeInfo is null)
        {
            if (MultiplayerContentPolicy.IsCanonicalArchiveId(gamemode))
                return null;

            gamemodeInfo = GamemodeCatalog.StockInfo(gamemode);
        }

        var parameters = gamemodeParameters is null ? new Dictionary<string, string>() : new(gamemodeParameters);
        var restriction = MultiplayerCarRestriction.Find(parameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName));

        if (restriction is null)
            return null;

        maxPlayers = (byte)Math.Clamp((int)maxPlayers, Math.Max(2, gamemodeInfo.MinPlayers), MatchGameplayInfo.MaxPlayers);
        var botCount = Math.Clamp(bots, 0, maxPlayers - gamemodeInfo.MinPlayers);
        var botCar = botCount > 0 ? restriction.PickBotCar() : MultiplayerContentPolicy.DefaultCar;

        if (botCar is null)
            return null;

        parameters[MultiplayerCarRestriction.RuleName] = restriction.Id;
        parameters.Remove(CarPoolRule.RuleName);
        parameters[LagPredictionRule.RuleName] = LagPredictionRule.Normalize(
            parameters.GetValueOrDefault(LagPredictionRule.RuleName, LagPredictionRule.EnabledValue)
        );

        lock (_lock)
        {
            // Creating a second session must not leave the first one behind holding the creator
            // alone: nobody else could ever start it, and it stays in the list for ever.
            if (creator.InSession is { } current && _sessions.TryGetValue(current.SessionIndex, out var previous))
                RemovePlayer(previous, creator);

            var session = new GameSession
            {
                Id = Interlocked.Increment(ref _maxSessionId),
                CreatorId = creator.Id,
                CreatorName = creator.Name,
                StageName = gamemodeInfo.Arena ?? stageName,
                MaxPlayers = maxPlayers,
                Gamemode = gamemode,
                GamemodeInfo = gamemodeInfo,
                GamemodeParameters = parameters,
                Players = new ConcurrentDictionary<byte, Guid> { [0] = creator.Id },
                BotCount = botCount,
                Bots = SessionBots.Place([0], botCount, creator.Id, maxPlayers, botCar)
            };

            foreach (var (slot, _) in session.AllSlots().ToArray())
                AssignTeam(session, slot);

            creator.InSession = (0, session.Id);

            if (!_sessions.TryAdd(session.Id, session))
                return null;

            return session;
        }
    }

    /// <summary>
    /// Attempts to join a session. Handles auto-leave from any existing session.
    /// Returns (sessionJoined, oldSessionLeft).
    /// </summary>
    public (GameSession? Joined, GameSession? Left) JoinSession(uint clientIndex, uint sessionId, Guid inviteId = default)
    {
        var player = players.Get(clientIndex);

        if (player is null)
            return (null, null);

        // Two joins arriving at once must not both take the same free slot.

        lock (_lock)
        {
            if (player.Banned || player.IsInGame)
                return (null, null);

            // Already in it: re-leaving would end a session that only this player is in.

            if (player.InSession is { } already && already.SessionIndex == sessionId)
                return (_sessions.TryGetValue(sessionId, out var joinedCurrent) ? joinedCurrent : null, null);

            if (!_sessions.TryGetValue(sessionId, out var target)
                || target.State != SessionState.NotStarted
                || !HasOpenSlot(target))
                return (null, null);

            if (inviteId != Guid.Empty)
            {
                if (!target.Invites.TryGetValue(player.AccountId, out var invite)
                    || invite.Id != inviteId
                    || invite.ExpiresAtUnixMs <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                    return (null, null);
            }
            else if (target.RemovedAccounts.ContainsKey(player.AccountId))
                return (null, null);

            GameSession? leftSession = null;

            if (player.InSession is { } current && _sessions.TryGetValue(current.SessionIndex, out var leaving))
            {
                RemovePlayer(leaving, player);
                leftSession = leaving;
            }

            byte playerIndex = 0;
            while (target.Players.ContainsKey(playerIndex) || target.Bots.ContainsKey(playerIndex))
                playerIndex++;

            target.Players[playerIndex] = player.Id;
            AssignTeam(target, playerIndex);
            player.InSession = (playerIndex, target.Id);
            target.Invites.Remove(player.AccountId);
            target.RemovedAccounts.TryRemove(player.AccountId, out _);

            return (target, leftSession);
        }
    }

    /// <summary>Leaves the player's current session. Returns the session left, if any.</summary>
    public GameSession? LeaveSession(uint clientIndex, uint sessionId)
    {
        var player = players.Get(clientIndex);

        if (player is null)
            return null;

        lock (_lock)
        {
            if (player.InSession is not { } current
                || current.SessionIndex != sessionId
                || !_sessions.TryGetValue(sessionId, out var session))
                return null;

            RemovePlayer(session, player);

            return session;
        }
    }

    /// <summary>
    /// Takes a player out of whichever session it is in, as its connection going away does.
    /// Returns the session left, or null when it was not in one.
    /// </summary>
    public GameSession? RemovePlayer(PlayerRegistry.ClientInfo player)
    {
        lock (_lock)
        {
            if (player.InSession is not { } current || !_sessions.TryGetValue(current.SessionIndex, out var session))
                return null;

            RemovePlayer(session, player);

            return session;
        }
    }

    /// <summary>
    /// Removes a player from a session and keeps the session in a state someone can actually
    /// start. The caller holds <see cref="_lock"/>.
    /// </summary>
    private void RemovePlayer(GameSession session, PlayerRegistry.ClientInfo player)
    {
        if (player.InSession is { } current && current.SessionIndex == session.Id)
        {
            session.Players.TryRemove(KeyValuePair.Create(current.PlayerIndex, player.Id));
            session.ReadyPlayers.Remove(player.Id);
            session.SlotTeams.Remove(current.PlayerIndex);
            player.InSession = null;
        }

        // A session nobody is in can never start and nobody can join it: it is dropped by the
        // pruner once it is marked finished.

        if (session.Players.IsEmpty)
        {
            // The race result can arrive after the last client goes back to the lobby.

            if (session.State == SessionState.Started)
            {
                session.ClosesAtUnixMs = DateTimeOffset.UtcNow.AddSeconds(FinishedLingerSeconds)
                    .ToUnixTimeMilliseconds();

                return;
            }

            session.State = SessionState.Finished;

            // A finished race with placings is still a thing to read. Its existing deadline
            // stands; one that was emptied before finishing gets no linger window.

            if (session.ClosesAtUnixMs == 0 && session.FinalStandings.Length > 0)
            {
                session.ClosesAtUnixMs = DateTimeOffset.UtcNow
                    .AddSeconds(FinishedLingerSeconds)
                    .ToUnixTimeMilliseconds();
            }

            return;
        }

        // Only the creator may start a race, and the client hides START for everyone else - so
        // a session that loses its creator while others remain is a dead end that sits in the
        // list for ever. Hand it to the next human instead. This also covers a race that is
        // about to fail and be put back to NotStarted, and a running one keeps a live owner.

        if (session.Players.Values.Contains(session.CreatorId))
            return;

        var successorId = session.Players.OrderBy(slot => slot.Key).First().Value;
        var successor = players.Get(successorId);

        if (successor is null)
            return;

        session.CreatorId = successor.Id;
        session.CreatorName = successor.Name;
        session.Invites.Clear();

        // The client that fielded a bot is the one that simulates it, so the bots follow the
        // creator. Left on the departed id they would be owned by nobody and never move.
        foreach (var slot in session.Bots.Keys.ToArray())
            session.Bots[slot] = session.Bots[slot] with { OwnerId = successor.Id };
    }

    private GameSession? OpenGameOwnedBy(uint clientIndex, uint sessionId)
        => players.Get(clientIndex) is { Banned: false } host
           && host.InSession?.SessionIndex
           == sessionId
           && _sessions.TryGetValue(sessionId, out var session)
           && session.CreatorId == host.Id
           && session.State == SessionState.NotStarted ? session : null;

    private static bool HasOpenSlot(GameSession session) => session.Players.Count + session.Bots.Count < session.MaxPlayers;

    public bool KickGamePlayer(uint clientIndex, uint sessionId, Guid playerId)
    {
        lock (_lock)
        {
            if (playerId == Guid.Empty
                || OpenGameOwnedBy(clientIndex, sessionId) is not { } session
                || session.CreatorId == playerId)
                return false;

            if (players.Get(playerId) is { AccountId: > 0, InSession: { } current } player
                && current.SessionIndex == sessionId
                && session.Players.TryGetValue(current.PlayerIndex, out var occupant)
                && occupant == playerId)
            {
                session.RemovedAccounts.TryAdd(player.AccountId, 0);
                session.Invites.Remove(player.AccountId);
                RemovePlayer(session, player);

                return true;
            }

            var bot = session.Bots.FirstOrDefault(slot => slot.Value.Id == playerId);

            if (bot.Value.Id != playerId)
                return false;

            var bots = new Dictionary<byte, ServerSidePlayerInfo>(session.Bots);
            bots.Remove(bot.Key);
            session.Bots = bots;
            session.BotCount = bots.Count;
            session.SlotTeams.Remove(bot.Key);

            return true;
        }
    }

    public (Guid Id, string CreatorName, long ExpiresAtUnixMs)? InviteGamePlayer(uint clientIndex, uint sessionId, Guid playerId)
    {
        lock (_lock)
        {
            if (OpenGameOwnedBy(clientIndex, sessionId) is not { } session
                || !HasOpenSlot(session)
                || players.Get(playerId) is not { IsAuthenticated: true, AccountId: > 0, Banned: false } player
                || player.InSession?.SessionIndex
                == sessionId)
                return null;

            var now = DateTimeOffset.UtcNow;
            var nowUnixMs = now.ToUnixTimeMilliseconds();
            foreach (var account in session.Invites.Where(entry => entry.Value.ExpiresAtUnixMs <= nowUnixMs)
                .Select(entry => entry.Key).ToArray())
                session.Invites.Remove(account);

            var invite = (Id: Guid.NewGuid(), ExpiresAtUnixMs: now.AddMinutes(1).ToUnixTimeMilliseconds());
            session.Invites[player.AccountId] = invite;

            return (invite.Id, session.CreatorName, invite.ExpiresAtUnixMs);
        }
    }

    /// <summary>Puts a new slot on the smallest team. The caller holds <see cref="_lock"/>.</summary>
    private static void AssignTeam(GameSession session, byte slot)
    {
        if (session.GamemodeInfo.Teams > 0)
            session.SlotTeams[slot] = Enumerable.Range(1, session.GamemodeInfo.Teams)
                .Select(team => (byte)team)
                .MinBy(team => session.SlotTeams.Values.Count(other => other == team));
    }

    /// <summary>Players pick their own team; the host picks for the bots.</summary>
    public bool SetTeam(uint clientIndex, uint sessionId, Guid playerId, byte team)
    {
        lock (_lock)
        {
            if (players.Get(clientIndex) is not { Banned: false } player
                || player.InSession is not { } membership
                || membership.SessionIndex != sessionId
                || !_sessions.TryGetValue(sessionId, out var session)
                || session.State != SessionState.NotStarted
                || team < 1
                || team > session.GamemodeInfo.Teams)
                return false;

            var slot = membership.PlayerIndex;

            if (playerId != player.Id)
            {
                var bot = session.Bots.FirstOrDefault(entry => entry.Value.Id == playerId);

                if (session.CreatorId != player.Id || playerId == Guid.Empty || bot.Value.Id != playerId)
                    return false;

                slot = bot.Key;
            }

            if (session.SlotTeams.GetValueOrDefault(slot) == team)
                return false;

            session.SlotTeams[slot] = team;

            return true;
        }
    }

    /// <summary>The host picks a bot's car, from those the game allows.</summary>
    public bool SetBotCar(uint clientIndex, uint sessionId, Guid botId, string carName)
    {
        lock (_lock)
        {
            if (botId == Guid.Empty
                || OpenGameOwnedBy(clientIndex, sessionId) is not { } session
                || session.GamemodeInfo.PicksCars
                || MultiplayerCarRestriction.Find(
                    session.GamemodeParameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName)
                )?.Allows(carName)
                != true)
                return false;

            var (slot, bot) = session.Bots.FirstOrDefault(entry => entry.Value.Id == botId);
            var car = MultiplayerContentPolicy.CoerceCar(carName);

            if (bot.Id != botId || bot.CarName == car)
                return false;

            // Lobby snapshots can read the old dictionary while the car is being changed.
            session.Bots = new Dictionary<byte, ServerSidePlayerInfo>(session.Bots) { [slot] = bot with { CarName = car } };

            return true;
        }
    }

    public bool SetGameRule(uint clientIndex, uint sessionId, string name, string value)
    {
        lock (_lock)
        {
            if (OpenGameOwnedBy(clientIndex, sessionId) is not { } session
                || name is null
                || value is null
                || !session.GamemodeParameters.TryGetValue(name, out var current)
                || current == value)
                return false;

            if (name == MultiplayerCarRestriction.RuleName)
            {
                if (MultiplayerCarRestriction.Find(value) is not { } restriction)
                    return false;

                value = restriction.Id;

                if (current == value)
                    return false;

                if (session.Bots.Count > 0)
                {
                    if (restriction.PickBotCar() is not { } botCar)
                        return false;

                    session.Bots = session.Bots.ToDictionary(
                        slot => slot.Key,
                        slot => restriction.Allows(slot.Value.CarName) ? slot.Value : slot.Value with { CarName = botCar }
                    );
                }
            }

            if (name == LagPredictionRule.RuleName)
            {
                value = LagPredictionRule.Normalize(value);

                if (current == value)
                    return false;
            }

            // Lobby snapshots can read the old dictionary while the rule is being updated.
            session.GamemodeParameters = new(session.GamemodeParameters) { [name] = value };
            session.ReadyPlayers.Clear();
            session.ReadyRevision++;

            return true;
        }
    }

    /// <summary>Starts an open session when its host and every other human are ready.</summary>
    public bool StartRace(uint clientIndex, uint sessionId)
    {
        lock (_lock)
        {
            if (OpenGameOwnedBy(clientIndex, sessionId) is not { } session
                || session.Players.Count < session.GamemodeInfo.MinPlayers
                || !session.Players.Values.All(session.ReadyPlayers.Contains))
                return false;

            var participants = session.Players.Values.Select(players.Get).ToArray();

            if (participants.Any(participant => participant is null or { Banned: true }))
                return false;

            foreach (var participant in participants)
                participant!.IsInGame = true;

            session.State = SessionState.Started;
            session.StartTime = null;
            session.Invites.Clear();

            return true;
        }
    }

    /// <summary>
    /// Checks for timed-out sessions (WaitingToLoad past StartTime).
    /// Returns sessions that have timed out. Caller must handle cleanup + notification.
    /// </summary>
    public List<GameSession> CheckTimeouts()
    {
        var timedOut = new List<GameSession>();

        foreach (var (_, session) in _sessions)
        {
            // The deadline is absolute (StartTime = now + 20s), so it is reached once, not
            // every second after - which is why the state has to change when it fires.

            if (session.State == SessionState.WaitingToLoad
                && session.StartTime is { } startTime
                && DateTimeOffset.UtcNow >= startTime)
            {
                session.State = SessionState.Finished;
                // A load timeout has no placings to read; it is dropped on the next prune.
                session.ClosesAtUnixMs = 0;
                timedOut.Add(session);

                // Players are keyed by slot to the player *id*, and IsInGame is tracked in the
                // registry by connection index. Looking up by id always missed, so every client
                // stayed flagged in-game and could not start anything again.

                foreach (var id in session.Players.Values)
                {
                    var player = players.Get(id);

                    if (player is null)
                        continue;
                    player.InSession = null;
                    player.IsInGame = false;
                }
            }
        }

        return timedOut;
    }

    /// <summary>
    /// Removes sessions that are over or empty so the lobby list does not grow forever.
    /// Only sessions in a terminal state are dropped; a race in progress stays visible.
    /// </summary>
    public bool PruneFinished()
    {
        var removed = false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        foreach (var (id, session) in _sessions)
        {
            var empty = session.State == SessionState.NotStarted && session.Players.IsEmpty;
            // A finished race stays viewable long enough to read the placings. No deadline
            // means it was emptied rather than finished, so it goes now.
            var expired = session.State == SessionState.Finished
                          && (session.ClosesAtUnixMs == 0 || session.ClosesAtUnixMs <= now);
            var abandoned = session.State == SessionState.Started
                            && session.Players.IsEmpty
                            && session.ClosesAtUnixMs > 0
                            && session.ClosesAtUnixMs <= now;

            if (!empty && !expired && !abandoned)
                continue;

            foreach (var playerId in session.Players.Values)
            {
                var player = players.Get(playerId);

                if (player?.InSession?.SessionIndex != id)
                    continue;
                player.InSession = null;
                player.IsInGame = false;
            }

            removed |= _sessions.TryRemove(id, out _);
        }

        return removed;
    }

    /// <summary>
    /// Ends a session that nobody is in any more. Its state moves to Finished so the next
    /// <see cref="PruneFinished"/> drops it, and the lobby stops offering it as a race to watch.
    /// </summary>
    public void AbortSession(uint sessionId)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out var session))
                session.State = SessionState.Finished;
        }
    }

    /// <summary>Marks a player as ready/unready in their session.</summary>
    public bool SetPlayerReady(uint clientIndex, uint sessionId, bool isReady, uint readyRevision)
    {
        var player = players.Get(clientIndex);

        lock (_lock)
        {
            if (player is null || player.Banned || player.InSession?.SessionIndex != sessionId
                || !_sessions.TryGetValue(sessionId, out var session)
                || session.State != SessionState.NotStarted)
                return false;

            if (!isReady)
                return session.ReadyPlayers.Remove(player.Id);

            var restriction = MultiplayerCarRestriction.Find(
                session.GamemodeParameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName)
            );

            return session.ReadyRevision == readyRevision
                   && (session.GamemodeInfo.PicksCars || restriction?.Allows(player.Vehicle) == true)
                   && session.ReadyPlayers.Add(player.Id);
        }
    }

    /// <summary>
    /// A player's entry in the race. In a gamemode that picks the cars theirs is never driven, but it still has
    /// to be one the game allows.
    /// </summary>
    internal static ServerSidePlayerInfo RosterEntry(GameSession session, byte slot, PlayerRegistry.ClientInfo player)
    {
        var entry = new ServerSidePlayerInfo
        {
            Id = player.Id,
            PlayerName = player.Name,
            CarName = player.Vehicle,
            Color = player.Color,
            CarColors = player.CarColors,
            Wheels = player.Wheels,
            Cosmetics = player.Cosmetics,
            AccountId = player.AccountId,
            Banned = player.Banned,
            Muted = player.Muted,
            Team = session.SlotTeams.GetValueOrDefault(slot)
        };

        return session.GamemodeInfo.PicksCars
               && MultiplayerCarRestriction.Find(
                   session.GamemodeParameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName)
               ) is { } restriction
               && !restriction.Allows(player.Vehicle)
               && restriction.PickBotCar() is { } allowed
            ? entry with { CarName = allowed, CarColors = [], Wheels = null, Cosmetics = null }
            : entry;
    }

    internal void UpdatePlayerCar(PlayerRegistry.ClientInfo player, C2S_PlayerIdentity identity)
    {
        lock (_lock)
        {
            var vehicle = MultiplayerContentPolicy.CoerceCar(identity.SelectedVehicle);
            if (vehicle != player.Vehicle
                && player.InSession is { } membership
                && _sessions.TryGetValue(membership.SessionIndex, out var session))
                session.ReadyPlayers.Remove(player.Id);

            player.Vehicle = vehicle;
            player.Color = identity.Color;
            player.CarColors = vehicle == identity.SelectedVehicle ? CarPaint.NormalizeColors(identity.CarColors) : [];
            player.Wheels = vehicle == identity.SelectedVehicle ? CarWheels.Normalize(identity.Wheels) : null;
            player.RequestedCosmetics = vehicle == identity.SelectedVehicle ? CarCosmetics.Normalize(identity.Cosmetics) : null;
            RestrictCosmetics(player);
        }
    }

    internal void ApplyEntitlements(PlayerRegistry.ClientInfo player, CosmeticItem[] items)
    {
        lock (_lock)
        {
            player.Entitlements = items;
            RestrictCosmetics(player);
        }
    }

    private static void RestrictCosmetics(PlayerRegistry.ClientInfo player)
        => player.Cosmetics = player.RequestedCosmetics is { } requested
            ? CosmeticEntitlements.Restrict(requested, player.Vehicle, player.Entitlements)
            : null;

    internal uint[] ReopenAfterFailedStart(uint sessionId)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var session) || session.State != SessionState.Started)
                return [];

            var clients = new List<uint>();

            foreach (var id in session.Players.Values)
            {
                if (players.Get(id) is not { } player)
                    continue;

                player.IsInGame = false;
                clients.Add(player.ClientIndex);
            }

            session.ReadyPlayers.Clear();
            session.ReadyRevision++;
            session.State = session.Players.IsEmpty ? SessionState.Finished : SessionState.NotStarted;
            session.StartTime = null;

            return [.. clients];
        }
    }

    /// <summary>How long a finished race stays listed with its placings.</summary>
    public const int FinishedLingerSeconds = 60;

    public class GameSession
    {
        public required uint Id { get; set; }
        public required Guid CreatorId { get; set; }
        public required string CreatorName { get; set; }
        public required string StageName { get; set; }
        public int MaxPlayers { get; set; }
        public ConcurrentDictionary<byte, Guid> Players { get; set; } = [];
        internal HashSet<Guid> ReadyPlayers { get; } = [];
        public uint ReadyRevision { get; internal set; }
        internal ConcurrentDictionary<int, byte> RemovedAccounts { get; } = [];
        internal Dictionary<int, (Guid Id, long ExpiresAtUnixMs)> Invites { get; } = [];

        /// <summary>
        /// Slots filled by bots, by slot. Kept apart from <see cref="Players"/> because a bot has
        /// no connection: every path that maps a slot back to a client would otherwise have to
        /// special-case an id the registry does not know.
        /// </summary>
        public Dictionary<byte, ServerSidePlayerInfo> Bots { get; set; } = [];

        /// <summary>Configured number of reserved bot slots.</summary>
        public int BotCount { get; set; }

        public DateTimeOffset? StartTime { get; set; }

        /// <summary>Unix ms at which this finished race is dropped; zero means it is not lingering.</summary>
        public long ClosesAtUnixMs { get; set; }

        /// <summary>The final order reported by the game master; empty if none was reported.</summary>
        public SessionStanding[] FinalStandings { get; set; } = [];

        public SessionState State { get; set; } = SessionState.NotStarted;
        public string Gamemode { get; set; } = DefaultGamemodes.PvP;
        public required GamemodeInfo GamemodeInfo { get; init; }
        public Dictionary<string, string> GamemodeParameters { get; set; } = [];

        /// <summary>Team by slot, humans and bots; empty in a gamemode without teams.</summary>
        internal Dictionary<byte, byte> SlotTeams { get; } = [];

        /// <summary>Every occupied slot, humans and bots, in slot order.</summary>
        public IEnumerable<(byte Slot, Guid Id)> AllSlots()
            => Players.Select(kv => (kv.Key, kv.Value)).Concat(Bots.Keys.Select(b => (b, Guid.Empty)))
                .OrderBy(e => e.Item1);

        /// <summary>True when the slot is a bot rather than a connected human.</summary>
        public bool IsBot(byte slot) => Bots.ContainsKey(slot);
    }
}
