using SharedMemory;
using TightPack;

namespace NFMWorld.Server.SharedMemory;

/// <summary>
/// Typed TightPack request/response channel over a <see cref="RpcBuffer"/>, used between the game master
/// and one race worker. The first instance on a channel name is the owner (the game master); the second
/// opens it (the worker). Both ends can send.
/// </summary>
public sealed class RpcBridge : IDisposable
{
    private readonly RpcBuffer _rpcBuffer;
    private volatile bool _disposed;

    /// <summary>Whether this instance created the channel.</summary>
    public bool IsMaster => _rpcBuffer.IsChannelOwner;

    public bool IsConnected => !_disposed && !_rpcBuffer.DisposeFinished;

    public RpcStatistics Statistics => _rpcBuffer.Statistics;

    /// <param name="channelName">Unique channel name shared by both ends.</param>
    /// <param name="handler">Handles requests from the remote side. Runs on a buffer thread.</param>
    /// <param name="bufferCapacity">Node size in bytes. Only the owner's value is used.</param>
    /// <param name="bufferNodeCount">Nodes per ring. Only the owner's value is used.</param>
    public RpcBridge(
        string channelName,
        Func<RpcMessage, RpcMessage> handler,
        int bufferCapacity = WorkerProtocolLimits.RingBufferCapacity,
        int bufferNodeCount = WorkerProtocolLimits.RingNodeCount
    )
    {
        _rpcBuffer = new RpcBuffer(
            channelName,
            (_, requestData) =>
            {
                RpcMessage response;

                try
                {
                    response = handler(TightPackSerializer.Deserialize<RpcMessage>(requestData));
                }
                catch (Exception ex)
                {
                    response = RpcMessage.Error(ex.Message);
                }

                return TightPackSerializer.Serialize(response);
            },
            new RpcBufferOptions { BufferCapacity = bufferCapacity, BufferNodeCount = bufferNodeCount }
        );
    }

    /// <exception cref="TimeoutException">The remote side did not respond in time.</exception>
    /// <exception cref="ObjectDisposedException">The bridge was disposed.</exception>
    public async Task<RpcMessage> SendAsync(
        RpcMessage message,
        int timeoutMs = 30000,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();

        var response = await _rpcBuffer.RemoteRequestAsync(
            TightPackSerializer.Serialize(message),
            timeoutMs,
            cancellationToken
        );

        if (!response.Success)
        {
            throw new TimeoutException(
                $"RPC request of type {message.Type} timed out after {timeoutMs}ms. "
                + "The remote side may have crashed or be unresponsive."
            );
        }

        return TightPackSerializer.Deserialize<RpcMessage>(response.Data!);
    }

    /// <summary>Blocking <see cref="SendAsync"/>.</summary>
    public RpcMessage Send(
        RpcMessage message,
        int timeoutMs = 30000,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();

        var response = _rpcBuffer.RemoteRequest(
            TightPackSerializer.Serialize(message),
            timeoutMs,
            cancellationToken
        );

        if (!response.Success)
        {
            throw new TimeoutException(
                $"RPC request of type {message.Type} timed out after {timeoutMs}ms."
            );
        }

        return TightPackSerializer.Deserialize<RpcMessage>(response.Data!);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _rpcBuffer.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(RpcBridge));
    }
}
