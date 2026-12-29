using TightPack;
using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Packets.C2S;

namespace NFMWorldLibrary.Gamemodes.DotNet;

[PluginVisible(Visible.IncludingAllMembersOfType)]
public class PluginServerGamemode(
    ServerGamemodeParameters parameters,
    IServerGamemodeContext context,
    string gamemodeId,
    Dictionary<string, object>? config = null
)
    : BaseServerGamemode
{
    internal GameStateSnapshot? _snapshot;

    [PluginVisible] public Dictionary<string, object>? Config { get; } = config;

    public override string GamemodeId { get; } = gamemodeId;

    [PluginVisible] public ServerGamemodeParameters Parameters { get; } = parameters;

    [PluginVisible] public IReadOnlyList<ServerSidePlayerInfo> Players => Parameters.Players;

    /// <summary>The stage being raced on (checkpoints, lap count, geometry).</summary>
    [PluginVisible]
    public BackendStage CurrentStage => context.CurrentStage;

    [PluginVisible] protected double TicksPerSecond => context.TicksPerSecond;

    public override void Begin()
    {
        base.Begin();
        _snapshot = null;
    }

    /// <summary>
    /// Gets the latest relayed position for a player, or null if not yet received.
    /// Position data flows from <see cref="C2S_PlayerState"/> relay.
    /// </summary>
    [PluginVisible]
    public f64Vector3? GetPlayerPosition(Guid playerId) => context.GetPlayerPosition(playerId);

    /// <summary>
    /// Whether a player's last relayed state says their car is wasted, or null before the
    /// first state arrives.
    /// </summary>
    [PluginVisible]
    public bool? IsPlayerWasted(Guid playerId) => context.IsPlayerWasted(playerId);

    /// <summary>Tells the host which car a player drives now; see <see cref="IServerGamemodeContext.SetPlayerCar"/>.</summary>
    [PluginVisible]
    public void ReportPlayerCar(Guid playerId, string carName, CarModifiers modifiers)
        => context.SetPlayerCar(playerId, carName, modifiers);

    /// <summary>
    /// Broadcast a payload to all clients.
    /// </summary>
    /// <param name="payload">The payload.</param>
    [PluginVisible]
    public void BroadcastEvent(ReadOnlyMemory<byte> payload) => context.BroadcastEvent(payload);

    /// <summary>
    /// Broadcast a payload to all clients.
    /// </summary>
    /// <param name="payload">The payload.</param>
    [PluginVisible]
    public void BroadcastEvent<T>(T payload)
        where T : ITightPackable<T> =>
        BroadcastEvent((ReadOnlyMemory<byte>)TightPackSerializer.Serialize(payload));

    public override GameStateSnapshot? GetStateSnapshot() => _snapshot;

    /// <summary>
    /// The live order for the match lobby, or null when this gamemode has nothing useful to
    /// publish before the race ends.
    /// </summary>
    [PluginVisible]
    public virtual RaceLiveState? GetLiveState() => null;

    [PluginVisible]
    public void FinishRace(TimeSpan raceDuration, RaceStanding[] standings, bool provisional = false) => _snapshot =
        new GameStateSnapshot()
    {
        IsFinished = true,
        IsProvisional = provisional,
        Results = new RaceResults()
        {
            GamemodeId = GamemodeId,
            RaceDuration = raceDuration,
            Standings = standings
        }
    };

    [PluginVisible]
    public void ResumeRace() => _snapshot = null;
}
