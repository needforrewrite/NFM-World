using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using TightPack;

namespace NFMWorld.Server.SharedMemory;

/// <summary>How to start another copy of the running program as a race worker.</summary>
public readonly record struct WorkerLaunch(string FileName, IReadOnlyList<string> Arguments)
{
    public static WorkerLaunch ForCurrentProcess()
    {
        var processPath = Environment.ProcessPath
                          ?? throw new InvalidOperationException("The process path is unknown, so a worker cannot be started.");

        return Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new WorkerLaunch(processPath, [Assembly.GetEntryAssembly()!.Location])
            : new WorkerLaunch(processPath, []);
    }
}

/// <summary>
/// The game master's end of one race's worker process. Nothing here blocks on the worker except
/// <see cref="Start"/>: the tick thread queues work, flushes it, drains events and polls
/// <see cref="CheckHealth"/>.
/// </summary>
public sealed class RaceWorkerHost : IDisposable
{
    private const int MaxQueuedClientEvents = WorkerProtocolLimits.MaxPendingCommandBatches
                                              * WorkerProtocolLimits
        .MaxClientEventsPerBatch;

    private const int MaxClientEventBytesPerBatch = 512 * 1024;

    private readonly ConcurrentQueue<WorkerEvents> _events = new();
    private readonly ConcurrentDictionary<Guid, WorkerPlayerFrame> _frames = new();
    private readonly object _commandLock = new();
    private readonly Queue<WorkerClientEvent> _clientEvents = new();
    private readonly List<Guid> _disconnects = [];
    private readonly List<uint> _attaches = [];
    private readonly CancellationTokenSource _exited = new();

    private RpcBridge _bridge = null!;
    private Process _process = null!;
    private IWorkerGroup _group = null!;
    private bool _startRace;
    private int _droppedClientEvents;

    private int _sendInFlight;
    private int _terminated;
    private Task? _teardown;
    private volatile string? _fault;
    private long _lastEventAt;

    public uint SessionId { get; }

    public int ProcessId { get; private set; }

    private RaceWorkerHost(uint sessionId)
    {
        SessionId = sessionId;
    }

    /// <summary>
    /// Starts the worker and waits for its gamemode to be built. Blocking: the caller is an HTTP
    /// request thread, never the tick thread.
    /// </summary>
    /// <exception cref="InvalidOperationException">The worker did not start; the message says why.</exception>
    public static RaceWorkerHost Start(WorkerLaunch launch, IWorkerSandbox sandbox, WorkerInit init)
    {
        var host = new RaceWorkerHost(init.SessionId);

        try
        {
            host.StartCore(launch, sandbox, init);

            return host;
        }
        catch
        {
            host._terminated = 1;
            host.Teardown(graceful: false);

            throw;
        }
    }

    private void StartCore(WorkerLaunch launch, IWorkerSandbox sandbox, WorkerInit init)
    {
        var channel = $"nfmw-race-{Guid.NewGuid():N}";

        // The owner has to exist before the worker opens it.
        _bridge = new RpcBridge(channel, OnWorkerMessage);
        _group = sandbox.CreateGroup($"{init.SessionId}-{channel[^8..]}");

        var startInfo = new ProcessStartInfo(launch.FileName)
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var argument in launch.Arguments)
            startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add("--race-worker");
        startInfo.ArgumentList.Add(channel);
        foreach (var (key, value) in sandbox.WorkerEnvironment)
            startInfo.Environment[key] = value;
        startInfo.Environment["NFMW_LOG_FILE_TAG"] = $"worker-{init.SessionId}-";

        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.Exited += (_, _) =>
        {
            try
            {
                _exited.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        };

        if (!_process.Start())
            throw new InvalidOperationException("The gamemode worker could not be started");

        ProcessId = _process.Id;
        _group.Add(_process.Id);

        RpcMessage reply;

        try
        {
            reply = _bridge.Send(RpcMessage.Create(RpcMessageType.Init, init), WorkerProtocolLimits.InitTimeoutMs, _exited.Token);
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException($"The gamemode worker exited during start (code {ExitCodeOrUnknown()})");
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("The gamemode worker did not start in time");
        }

        if (reply.Type == RpcMessageType.Error)
            throw new InvalidOperationException(reply.ErrorText);

        if (reply.Type != RpcMessageType.InitResult)
            throw new InvalidOperationException($"The gamemode worker answered start with {reply.Type}");

        var result = reply.Deserialize<WorkerInitResult>();

        if (!result.Ok)
            throw new InvalidOperationException(result.Error ?? "The gamemode failed to start");

        Volatile.Write(ref _lastEventAt, Environment.TickCount64);
        Logging.Info($"[GM] Worker for race {SessionId} started (pid {ProcessId})");
    }

    private string ExitCodeOrUnknown()
    {
        try
        {
            return _process.HasExited ? _process.ExitCode.ToString() : "unknown";
        }
        catch (InvalidOperationException)
        {
            return "unknown";
        }
    }

    // ── Parent → worker, all non-blocking ───────────────────────────

    public void QueueClientEvent(Guid clientId, byte[] payload)
    {
        if (payload.Length > WorkerProtocolLimits.MaxClientEventBytes)
        {
            Logging.Warning($"[GM] Dropping a {payload.Length} byte client event in race {SessionId}");

            return;
        }

        lock (_commandLock)
        {
            if (_clientEvents.Count >= MaxQueuedClientEvents)
            {
                if (_droppedClientEvents++ % 100 == 0)
                    Logging.Warning($"[GM] Race {SessionId} client event queue is full; dropping events");

                return;
            }

            _clientEvents.Enqueue(new WorkerClientEvent { ClientId = clientId, Payload = payload });
        }
    }

    public void QueueDisconnect(Guid clientId)
    {
        lock (_commandLock)
            _disconnects.Add(clientId);
    }

    public void QueueAttach(uint clientIndex)
    {
        lock (_commandLock)
            _attaches.Add(clientIndex);
    }

    public void QueueStartRace()
    {
        lock (_commandLock)
            _startRace = true;
    }

    /// <summary>Latest relayed state for a player; only players that changed since the last flush are resent.</summary>
    public void SetPlayerFrame(Guid playerId, f64Vector3 position, bool wasted)
    {
        _frames[playerId] = new WorkerPlayerFrame { PlayerId = playerId, Position = position, Wasted = wasted };
    }

    /// <summary>
    /// Sends everything queued as one batch. Sent even when empty: it is the worker's keep-alive.
    /// At most one batch is in flight; a tick that finds one pending leaves its work queued.
    /// </summary>
    public void Flush()
    {
        if (Volatile.Read(ref _terminated) != 0 || _fault is not null)
            return;

        if (Interlocked.CompareExchange(ref _sendInFlight, 1, 0) != 0)
            return;

        WorkerCommands batch;

        try
        {
            batch = BuildBatch();
        }
        catch
        {
            Volatile.Write(ref _sendInFlight, 0);

            throw;
        }

        _ = SendCommandsAsync(batch);
    }

    private WorkerCommands BuildBatch()
    {
        var frames = new List<WorkerPlayerFrame>();

        foreach (var key in _frames.Keys)
        {
            if (_frames.TryRemove(key, out var frame))
                frames.Add(frame);
        }

        lock (_commandLock)
        {
            var events = new List<WorkerClientEvent>();
            var bytes = 0;

            while (events.Count < WorkerProtocolLimits.MaxClientEventsPerBatch
                   && _clientEvents.TryPeek(out var next)
                   && (events.Count == 0 || bytes + next.Payload.Length <= MaxClientEventBytesPerBatch))
            {
                events.Add(_clientEvents.Dequeue());
                bytes += next.Payload.Length;
            }

            var batch = new WorkerCommands
            {
                ClientEvents = [.. events],
                Disconnected = [.. _disconnects],
                Attach = [.. _attaches],
                StartRace = _startRace,
                PlayerFrames = [.. frames],
            };

            _disconnects.Clear();
            _attaches.Clear();
            _startRace = false;

            return batch;
        }
    }

    private async Task SendCommandsAsync(WorkerCommands batch)
    {
        try
        {
            var reply = await _bridge.SendAsync(
                RpcMessage.Create(RpcMessageType.Commands, batch),
                WorkerProtocolLimits.CommandAckTimeoutMs
            );

            if (reply.Type == RpcMessageType.Error)
                Fault($"worker refused commands: {reply.ErrorText}");
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref _terminated) == 0)
                Fault($"command channel failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _sendInFlight, 0);
        }
    }

    // ── Worker → parent ─────────────────────────────────────────────

    private RpcMessage OnWorkerMessage(RpcMessage message)
    {
        if (message.Type != RpcMessageType.Events)
        {
            Fault($"unexpected {message.Type} message from the worker");

            return RpcMessage.Error("unexpected message");
        }

        var batch = message.Deserialize<WorkerEvents>();

        if (Validate(batch) is { } violation)
        {
            Fault($"worker protocol violation: {violation}");

            return RpcMessage.Error(violation);
        }

        if (_events.Count >= WorkerProtocolLimits.MaxPendingEventBatches)
        {
            Fault("event queue overflow");

            return RpcMessage.Error("event queue overflow");
        }

        _events.Enqueue(batch);
        Volatile.Write(ref _lastEventAt, Environment.TickCount64);

        return RpcMessage.Ack;
    }

    private static string? Validate(in WorkerEvents batch)
    {
        var items = batch.Items ?? [];

        if (items.Length > WorkerProtocolLimits.MaxItemsPerEvents)
            return $"{items.Length} items in one batch";

        var broadcasts = 0;
        var broadcastBytes = 0;

        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case WorkerEventKind.Broadcast:
                    var length = item.Payload?.Length ?? 0;
                    broadcastBytes += length;

                    if (length > WorkerProtocolLimits.MaxBroadcastBytes
                        || ++broadcasts > WorkerProtocolLimits.MaxBroadcastsPerTick
                        || broadcastBytes > WorkerProtocolLimits.MaxBroadcastBytesPerTick)
                    {
                        return "broadcast over the limit";
                    }

                    break;
                case WorkerEventKind.AttachState:

                    if ((item.Payload?.Length ?? 0) > WorkerProtocolLimits.MaxStateBytes)
                        return "state over the limit";

                    break;
                case WorkerEventKind.RaceStarted:

                    break;
                case WorkerEventKind.PlayerCar:

                    if (item.Car is not { CarName.Length: <= 128, Modifiers: not null })
                        return "malformed player car";

                    break;
                case WorkerEventKind.Finished:

                    if ((item.Results?.Standings?.Length ?? 0) > MatchGameplayInfo.MaxPlayers
                        || (item.Standings?.Length ?? 0) > MatchGameplayInfo.MaxPlayers)
                    {
                        return "standings over the limit";
                    }

                    break;
                case WorkerEventKind.Standings:

                    if ((item.Standings?.Length ?? 0) > MatchGameplayInfo.MaxPlayers)
                        return "standings over the limit";

                    break;
                default:

                    return $"unknown event kind {item.Kind}";
            }
        }

        return null;
    }

    public bool TryDequeueEvents(out WorkerEvents events) => _events.TryDequeue(out events);

    // ── Health and teardown ─────────────────────────────────────────

    private void Fault(string reason)
    {
        _fault ??= reason;
    }

    /// <summary>A description of why this worker can no longer be trusted with the race, or null. Never blocks.</summary>
    public string? CheckHealth()
    {
        if (Volatile.Read(ref _terminated) != 0)
            return null;

        if (_fault is { } fault)
            return fault;

        try
        {
            if (_process.HasExited)
                return $"worker exited with code {_process.ExitCode} {_group.DescribeExit()}".TrimEnd();
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (Environment.TickCount64 - Volatile.Read(ref _lastEventAt) > WorkerProtocolLimits.TickStallMs)
            return $"gamemode did not finish a tick for {WorkerProtocolLimits.TickStallMs} ms";

        return null;
    }

    /// <summary>Stops the worker in the background. Idempotent and safe on the tick thread.</summary>
    public void Terminate()
    {
        if (Interlocked.Exchange(ref _terminated, 1) != 0)
            return;

        _teardown = Task.Run(() => Teardown(graceful: true));
    }

    private void Teardown(bool graceful)
    {
        try
        {
            if (graceful && _bridge is not null && _process is not null)
            {
                try
                {
                    _bridge.Send(new RpcMessage { Type = RpcMessageType.Shutdown }, 500);
                }
                catch (Exception)
                {
                    // The worker may already be gone.
                }

                try
                {
                    _process.WaitForExit(500);
                }
                catch (InvalidOperationException)
                {
                }
            }

            if (_process is not null)
            {
                try
                {
                    if (!_process.HasExited)
                        _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(2000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }
        finally
        {
            _group?.Dispose();
            _bridge?.Dispose();
            _process?.Dispose();
            _exited.Dispose();
        }
    }

    public void Dispose()
    {
        Terminate();
        _teardown?.Wait(TimeSpan.FromSeconds(3));
    }
}
