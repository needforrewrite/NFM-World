using TightPack;

namespace NFMWorld.Server.SharedMemory;

/// <summary>
/// Envelope for game master ↔ race worker RPC. <see cref="Payload"/> is the TightPack-serialized
/// inner message selected by <see cref="Type"/>.
/// </summary>
[TightPackable]
public partial struct RpcMessage
{
    [TightPackOrder(0)] public RpcMessageType Type { get; set; }

    [TightPackOrder(1)] public byte[]? Payload { get; set; }

    public static RpcMessage Create<T>(RpcMessageType type, T inner)
        where T : ITightPackable<T>
    {
        return new RpcMessage
        {
            Type = type,
            Payload = TightPackSerializer.Serialize(inner)
        };
    }

    public static RpcMessage Ack => new() { Type = RpcMessageType.Ping };

    public static RpcMessage Error(string message)
    {
        return new RpcMessage { Type = RpcMessageType.Error, Payload = System.Text.Encoding.UTF8.GetBytes(message) };
    }

    public T Deserialize<T>()
        where T : ITightPackable<T>
    {
        return TightPackSerializer.Deserialize<T>(Payload)!;
    }

    public string ErrorText => Payload is null ? "" : System.Text.Encoding.UTF8.GetString(Payload);
}

public enum RpcMessageType : byte
{
    /// <summary>Empty acknowledgement.</summary>
    Ping = 0,

    /// <summary>Parent → worker. Payload: <see cref="WorkerInit"/>. Response: <see cref="InitResult"/>.</summary>
    Init = 1,

    /// <summary>Response to <see cref="Init"/>. Payload: <see cref="WorkerInitResult"/>.</summary>
    InitResult = 2,

    /// <summary>Parent → worker, once per parent tick (also the keep-alive). Payload: <see cref="WorkerCommands"/>.</summary>
    Commands = 3,

    /// <summary>Worker → parent, once per worker tick (also the heartbeat). Payload: <see cref="WorkerEvents"/>.</summary>
    Events = 4,

    /// <summary>Parent → worker: stop and exit.</summary>
    Shutdown = 5,

    /// <summary>Response carrying a UTF-8 error text in <see cref="RpcMessage.Payload"/>.</summary>
    Error = 255,
}
