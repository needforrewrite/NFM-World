using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using TightPack;

namespace NFMWorld.Server.SharedMemory;

/// <summary>
/// Bounds on what crosses the game master / race worker boundary. The worker enforces them on what a
/// plugin emits and the game master re-validates every batch it receives, because a channel
/// allocates by the length its sender claims.
/// </summary>
public static class WorkerProtocolLimits
{
    public const int RingBufferCapacity = 32 * 1024;
    public const int RingNodeCount = 8;

    public const int MaxBroadcastBytes = 64 * 1024;
    public const int MaxBroadcastsPerTick = 128;
    public const int MaxBroadcastBytesPerTick = 256 * 1024;
    public const int MaxStateBytes = 1024 * 1024;
    public const int MaxItemsPerEvents = 160;

    public const int MaxClientEventBytes = 16 * 1024;
    public const int MaxClientEventsPerBatch = 256;

    public const int MaxPendingCommandBatches = 256;
    public const int MaxPendingEventBatches = 1024;

    /// <summary>The game master kills a worker that has not completed a tick for this long.</summary>
    public const int TickStallMs = 3000;

    /// <summary>
    /// Must stay under the lobby's 15 s HTTP timeout for /create-race. A large custom stage takes
    /// several seconds to decompress and build its collision world, on top of process startup.
    /// </summary>
    public const int InitTimeoutMs = 12_000;

    public const int CommandAckTimeoutMs = 1000;

    /// <summary>A worker whose game master stopped sending commands exits after this long.</summary>
    public const int WorkerCommandStarvationMs = 10_000;

    public const int LiveStandingsIntervalMs = 1000;
    public const int TickIntervalMs = 50;
}

/// <summary>Parent → worker, once. Everything the worker needs to build the gamemode.</summary>
[TightPackable]
public partial struct WorkerInit
{
    [TightPackOrder(0)] public string GamemodeId { get; set; }
    [TightPackOrder(1)] public Dictionary<string, string> Parameters { get; set; }
    [TightPackOrder(2)] public string StageName { get; set; }

    /// <summary>In slot order (<see cref="MatchGameplayInfo.InSlotOrder"/>).</summary>
    [TightPackOrder(3)]
    public ServerSidePlayerInfo[] Players { get; set; }

    [TightPackOrder(4)] public uint SessionId { get; set; }
}

[TightPackable]
public partial struct WorkerInitResult
{
    [TightPackOrder(0)] public bool Ok { get; set; }
    [TightPackOrder(1)] public string? Error { get; set; }
}

[TightPackable]
public partial struct WorkerClientEvent
{
    [TightPackOrder(0)] public Guid ClientId { get; set; }
    [TightPackOrder(1)] public byte[] Payload { get; set; }
}

[TightPackable, TightPackAllowSerialize]
public partial struct WorkerPlayerFrame
{
    [TightPackOrder(0)] public Guid PlayerId { get; set; }
    [TightPackOrder(1)] public f64Vector3 Position { get; set; }
    [TightPackOrder(2)] public bool Wasted { get; set; }
}

/// <summary>
/// One batch per parent tick, applied by the worker in this order: player frames, disconnects,
/// client events, attaches, then the race start. Attach before start keeps a client's baseline
/// ahead of the start notice.
/// </summary>
[TightPackable]
public partial struct WorkerCommands
{
    [TightPackOrder(0)] public WorkerClientEvent[] ClientEvents { get; set; }
    [TightPackOrder(1)] public Guid[] Disconnected { get; set; }
    [TightPackOrder(2)] public uint[] Attach { get; set; }
    [TightPackOrder(3)] public bool StartRace { get; set; }
    [TightPackOrder(4)] public WorkerPlayerFrame[] PlayerFrames { get; set; }
}

public enum WorkerEventKind : byte
{
    /// <summary><see cref="WorkerEvent.Payload"/> goes to every client.</summary>
    Broadcast = 0,

    /// <summary>State for <see cref="WorkerEvent.ClientIndex"/>; a null payload means nothing to catch up on.</summary>
    AttachState = 1,

    /// <summary>The gamemode has actually started; the game master now tells the clients.</summary>
    RaceStarted = 2,

    /// <summary>Final <see cref="WorkerEvent.Results"/> plus the gamemode's last live order.</summary>
    Finished = 3,

    /// <summary>A fresh live order in <see cref="WorkerEvent.Standings"/>.</summary>
    Standings = 4,

    /// <summary>The gamemode put a player in <see cref="WorkerEvent.Car"/>.</summary>
    PlayerCar = 5,
}

[TightPackable]
public partial struct WorkerEvent
{
    [TightPackOrder(0)] public WorkerEventKind Kind { get; set; }
    [TightPackOrder(1)] public uint ClientIndex { get; set; }
    [TightPackOrder(2)] public byte[]? Payload { get; set; }
    [TightPackOrder(3)] public RaceResults? Results { get; set; }
    [TightPackOrder(4)] public RaceLiveStanding[]? Standings { get; set; }
    [TightPackOrder(5)] public WorkerPlayerCar? Car { get; set; }
}

[TightPackable]
public sealed partial record WorkerPlayerCar(Guid PlayerId, string CarName, CarModifiers Modifiers);

/// <summary>One per worker tick, empty or not: it is the heartbeat. Items are in emission order.</summary>
[TightPackable]
public partial struct WorkerEvents
{
    [TightPackOrder(0)] public uint Tick { get; set; }
    [TightPackOrder(1)] public WorkerEvent[] Items { get; set; }
}
