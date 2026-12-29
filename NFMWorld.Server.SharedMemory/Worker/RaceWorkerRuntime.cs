using System.Collections.Concurrent;
using System.Diagnostics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.DotNet;
using NFMWorldLibrary.Multiplayer;
using TightPack;

namespace NFMWorld.Server.SharedMemory;

/// <summary>
/// The race worker process: runs one race's server gamemode on a dedicated thread and talks to the
/// game master over a <see cref="RpcBridge"/>. Anything the plugin does wrong costs this process, not
/// the game master.
/// </summary>
public static class RaceWorkerRuntime
{
    public const int ExitShutdown = 0;
    public const int ExitParentUnreachable = 3;
    public const int ExitStarved = 4;
    public const int ExitInitFailed = 5;

    /// <summary>Runs until told to stop; returns the process exit code.</summary>
    public static int Run(string channelName)
    {
        using var worker = new RaceWorker();

        return worker.Run(channelName);
    }

    private sealed class RaceWorker : IDisposable
    {
        private readonly ConcurrentQueue<WorkerCommands> _commands = new();
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<WorkerEvent> _items = [];

        private RpcBridge? _bridge;
        private BaseGamemodeFactory? _factory;
        private IServerGamemode? _gm;
        private WorkerServerContext _context = null!;
        private Thread? _thread;

        private long _lastCommandAt;
        private volatile bool _stop;
        private int _initialized;
        private bool _started;
        private bool _finished;
        private long _lastStandingsAt;

        public int Run(string channelName)
        {
            Volatile.Write(ref _lastCommandAt, Environment.TickCount64);
            _bridge = new RpcBridge(channelName, Handle);

            return _exit.Task.GetAwaiter().GetResult();
        }

        // Runs on a buffer thread, never on the gamemode thread.
        private RpcMessage Handle(RpcMessage message)
        {
            switch (message.Type)
            {
                case RpcMessageType.Init:

                    return RpcMessage.Create(RpcMessageType.InitResult, Initialize(message.Deserialize<WorkerInit>()));

                case RpcMessageType.Commands:
                    Volatile.Write(ref _lastCommandAt, Environment.TickCount64);
                    if (_commands.Count < WorkerProtocolLimits.MaxPendingCommandBatches)
                        _commands.Enqueue(message.Deserialize<WorkerCommands>());
                    else
                        Logging.Warning("[Worker] Command queue full; dropping a batch");

                    return RpcMessage.Ack;

                case RpcMessageType.Shutdown:
                    _stop = true;

                    return RpcMessage.Ack;

                default:

                    return RpcMessage.Error($"unexpected {message.Type} message");
            }
        }

        private WorkerInitResult Initialize(WorkerInit init)
        {
            if (Interlocked.Exchange(ref _initialized, 1) != 0)
                return new WorkerInitResult { Error = "already initialized" };

            try
            {
                BackendGameSparker.Load();

                _factory = GamemodeFactory.Create(init.GamemodeId, init.Parameters ?? []);
                _context = new WorkerServerContext(new BackendStage(init.StageName), _items);
                _gm = _factory.CreateServerGamemode(
                    new ServerGamemodeParameters { Players = init.Players ?? [] },
                    _context
                )
                      ?? throw new InvalidOperationException($"Gamemode {init.GamemodeId} has no server side");
                _gm.Begin();

                Logging.Info(
                    $"[Worker] Race {init.SessionId} ready: {init.GamemodeId}, GC budget {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes} bytes"
                );
            }
            catch (Exception ex)
            {
                Logging.Error($"[Worker] Init failed: {ex}");

                // Exiting now would drop the channel before the game master reads the reason.
                _ = Task.Delay(2000).ContinueWith(_ => _exit.TrySetResult(ExitInitFailed));

                return new WorkerInitResult { Error = ex.Message };
            }

            _thread = new Thread(Loop) { IsBackground = true, Name = "RaceWorkerTick" };
            _thread.Start();

            return new WorkerInitResult { Ok = true };
        }

        private void Loop()
        {
            uint tick = 0;

            while (true)
            {
                if (_stop)
                {
                    Safe("End", () => _gm?.End());
                    Safe("Factory.End", () => _factory?.End());
                    _exit.TrySetResult(ExitShutdown);

                    return;
                }

                if (Environment.TickCount64 - Volatile.Read(ref _lastCommandAt) > WorkerProtocolLimits.WorkerCommandStarvationMs)
                {
                    Logging.Error("[Worker] The game master stopped sending commands; exiting");
                    _exit.TrySetResult(ExitStarved);

                    return;
                }

                _context.BeginTick();

                ApplyCommands();
                TickGamemode();

                if (!SendEvents(++tick))
                {
                    _exit.TrySetResult(ExitParentUnreachable);

                    return;
                }

                Thread.Sleep(WorkerProtocolLimits.TickIntervalMs);
            }
        }

        private void ApplyCommands()
        {
            while (_commands.TryDequeue(out var commands))
            {
                foreach (var frame in commands.PlayerFrames ?? [])
                    _context.SetFrame(frame);

                if (_gm is not { } gm)
                    continue;

                foreach (var clientId in commands.Disconnected ?? [])
                    Safe("OnClientDisconnected", () => gm.OnClientDisconnected(clientId));

                foreach (var clientEvent in commands.ClientEvents ?? [])
                    Safe("OnClientEvent", () => gm.OnClientEvent(clientEvent.ClientId, clientEvent.Payload));

                foreach (var clientIndex in commands.Attach ?? [])
                {
                    var state = Safe("CaptureState", () => gm.CaptureState());
                    byte[]? payload = null;

                    if (state is { Length: > 0 } captured)
                    {
                        if (captured.Length <= WorkerProtocolLimits.MaxStateBytes)
                            payload = captured.ToArray();
                        else
                            Logging.Warning($"[Worker] Dropping a {captured.Length} byte state capture");
                    }

                    Emit(new WorkerEvent { Kind = WorkerEventKind.AttachState, ClientIndex = clientIndex, Payload = payload });
                }

                if (commands.StartRace && !_started)
                {
                    _started = true;
                    _lastStandingsAt = Environment.TickCount64;
                    Safe("StartRace", gm.StartRace);
                    Emit(new WorkerEvent { Kind = WorkerEventKind.RaceStarted });
                }
            }
        }

        private void TickGamemode()
        {
            if (_gm is not { } gm)
                return;

            Safe("GameTick", gm.GameTick);
            var snapshot = Safe("GetStateSnapshot", () => gm.GetStateSnapshot());

            if (!_finished && snapshot is { IsFinished: true, IsProvisional: false, Results: { } results })
            {
                _finished = true;

                Emit(new WorkerEvent
                {
                    Kind = WorkerEventKind.Finished,
                    Results = ClampResults(results),
                    Standings = ClampStandings(
                        Safe("GetLiveState", () => (gm as PluginServerGamemode)?.GetLiveState()?.Standings)
                    ),
                });

                // The race is over; nothing calls the gamemode again.
                Safe("End", gm.End);
                Safe("Factory.End", () => _factory?.End());
                _gm = null;

                return;
            }

            if (_started
                && Environment.TickCount64 - _lastStandingsAt >= WorkerProtocolLimits.LiveStandingsIntervalMs)
            {
                _lastStandingsAt = Environment.TickCount64;

                if (ClampStandings(
                    Safe(
                        "GetLiveState",
                        () => (gm as PluginServerGamemode)?.GetLiveState()
                            ?.Standings
                    )
                ) is { } standings)
                    Emit(new WorkerEvent { Kind = WorkerEventKind.Standings, Standings = standings });
            }
        }

        private static RaceResults ClampResults(RaceResults results)
        {
            if (results.Standings.Length <= MatchGameplayInfo.MaxPlayers)
                return results;

            return new RaceResults
            {
                Standings = [.. results.Standings.Take(MatchGameplayInfo.MaxPlayers)],
                RaceDuration = results.RaceDuration,
                GamemodeId = results.GamemodeId,
            };
        }

        private static RaceLiveStanding[]? ClampStandings(RaceLiveStanding[]? standings) =>
            standings is null || standings.Length <= MatchGameplayInfo.MaxPlayers
                ? standings
                : [.. standings.Take(MatchGameplayInfo.MaxPlayers)];

        private void Emit(WorkerEvent item) => _items.Add(item);

        /// <summary>
        /// Sends this tick's events, in order, in as many batches as the item limit needs, and at least
        /// one: the batch is the heartbeat even when nothing happened.
        /// </summary>
        private bool SendEvents(uint tick)
        {
            var items = _items;

            try
            {
                var offset = 0;

                do
                {
                    var count = Math.Min(WorkerProtocolLimits.MaxItemsPerEvents, items.Count - offset);
                    var batch = new WorkerEvents { Tick = tick, Items = [.. items.Skip(offset).Take(count)] };
                    offset += count;

                    var reply = _bridge!.Send(RpcMessage.Create(RpcMessageType.Events, batch), 2000);

                    if (reply.Type == RpcMessageType.Error)
                    {
                        Logging.Error($"[Worker] The game master refused events: {reply.ErrorText}");

                        return false;
                    }
                } while (offset < items.Count);

                return true;
            }
            catch (Exception ex)
            {
                Logging.Error($"[Worker] Could not reach the game master: {ex.Message}");

                return false;
            }
            finally
            {
                _items.Clear();
            }
        }

        private static void Safe(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Logging.Error($"[Worker] {what} threw: {ex}");
            }
        }

        private static T? Safe<T>(string what, Func<T> func)
        {
            try
            {
                return func();
            }
            catch (Exception ex)
            {
                Logging.Error($"[Worker] {what} threw: {ex}");

                return default;
            }
        }

        public void Dispose() => _bridge?.Dispose();

        /// <summary>
        /// What the gamemode sees of the race. Broadcasts are clamped here, because this is the only
        /// place a plugin can write toward the channel.
        /// </summary>
        private sealed class WorkerServerContext(BackendStage stage, List<WorkerEvent> items) : IServerGamemodeContext
        {
            private readonly ConcurrentDictionary<Guid, (f64Vector3 Position, bool Wasted)> _frames = new();
            private int _broadcastCount;
            private int _broadcastBytes;
            private bool _warned;

            public BackendStage CurrentStage { get; } = stage;

            public f64Vector3? GetPlayerPosition(Guid playerId) =>
                _frames.TryGetValue(playerId, out var frame) ? frame.Position : null;

            public bool? IsPlayerWasted(Guid playerId) =>
                _frames.TryGetValue(playerId, out var frame) ? frame.Wasted : null;

            public void SetFrame(WorkerPlayerFrame frame) => _frames[frame.PlayerId] = (frame.Position, frame.Wasted);

            public void BeginTick()
            {
                _broadcastBytes = 0;
                _broadcastCount = 0;
                _warned = false;
            }

            public void SetPlayerCar(Guid playerId, string carName, CarModifiers modifiers)
            {
                // Only the last car of a tick matters, which also bounds how many are sent.
                items.RemoveAll(item => item.Car?.PlayerId == playerId);
                items.Add(
                    new WorkerEvent
                    {
                        Kind = WorkerEventKind.PlayerCar, Car = new WorkerPlayerCar(playerId, carName, modifiers)
                    }
                );
            }

            public void BroadcastEvent(ReadOnlyMemory<byte> payload)
            {
                if (payload.Length > WorkerProtocolLimits.MaxBroadcastBytes
                    || _broadcastCount >= WorkerProtocolLimits.MaxBroadcastsPerTick
                    || _broadcastBytes + payload.Length > WorkerProtocolLimits.MaxBroadcastBytesPerTick)
                {
                    if (!_warned)
                    {
                        _warned = true;
                        Logging.Warning("[Worker] Dropping broadcasts over the per-tick limit");
                    }

                    return;
                }

                _broadcastBytes += payload.Length;
                _broadcastCount++;
                items.Add(new WorkerEvent { Kind = WorkerEventKind.Broadcast, Payload = payload.ToArray() });
            }
        }
    }
}
