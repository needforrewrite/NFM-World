using System.Collections.Concurrent;

namespace NFMWorld.Discord;

public interface IDiscordIpcConnection : IAsyncDisposable
{
    /// <summary>Called off the game thread.</summary>
    Action<DiscordEvent>? EventReceived { get; set; }

    /// <summary>Completes once Discord accepted the handshake.</summary>
    Task Ready { get; }

    /// <summary>Completes once the pipe closed or failed.</summary>
    Task Closed { get; }

    Task SendAsync(byte[] frame, CancellationToken ct);
}

/// <summary>
/// Owns the connection to the Discord client. The game offers its current presence whenever it likes;
/// only the latest one is sent, and no faster than Discord allows.
/// </summary>
public sealed class DiscordPresenceService(
    Func<CancellationToken, Task<string?>> resolveClientId,
    Func<CancellationToken, Task<IDiscordIpcConnection?>> connect,
    int sendIntervalMs = DiscordPresenceService.DefaultSendIntervalMs
) : IDisposable
{
    // Discord accepts five updates per 20 seconds.
    private const int DefaultSendIntervalMs = 4000;
    private const int PollMs = 250;
    private const int ReadyTimeoutMs = 10_000;
    private const int ConnectRetryMs = 15_000;
    private const int ClientIdRetryMs = 60_000;

    private readonly CancellationTokenSource _cancellation = new();
    private readonly ConcurrentQueue<DiscordEvent> _events = new();
    private readonly ConcurrentQueue<string> _acceptedUsers = new();
    private volatile DiscordPresence? _desired;
    private volatile bool _enabled;
    private Task? _loop;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cancellation.Token));

    public void SetEnabled(bool enabled) => _enabled = enabled;

    public void SetPresence(DiscordPresence? presence) => _desired = presence?.Normalize();

    public bool TryGetEvent([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DiscordEvent? received)
        => _events.TryDequeue(out received);

    public void AcceptJoinRequest(string userId) => _acceptedUsers.Enqueue(userId);

    private async Task RunAsync(CancellationToken ct)
    {
        string? clientId = null;

        try
        {
            while (true)
            {
                if (!_enabled)
                {
                    await Task.Delay(PollMs, ct);

                    continue;
                }

                try
                {
                    clientId ??= await resolveClientId(ct);

                    if (clientId is not null && await connect(ct) is { } opened)
                    {
                        await using var connection = opened;
                        await PumpAsync(connection, clientId, ct);
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // Discord is optional: it may be closed, restarting, or the archive unreachable.
                }

                if (_enabled)
                    await Task.Delay(clientId is null ? ClientIdRetryMs : ConnectRetryMs, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    public static bool IsValidClientId(string? value)
        => value is { Length: >= 15 and <= 25 } && value.All(char.IsAsciiDigit);

    private async Task PumpAsync(IDiscordIpcConnection connection, string clientId, CancellationToken ct)
    {
        connection.EventReceived = _events.Enqueue;
        await connection.SendAsync(DiscordIpcProtocol.EncodeHandshake(clientId), ct);
        await Task.WhenAny(connection.Ready, connection.Closed, Task.Delay(ReadyTimeoutMs, ct));

        if (!connection.Ready.IsCompletedSuccessfully)
            return;

        DiscordPresence? sent = null;
        var nonce = 0;
        var nextSend = 0L;
        _acceptedUsers.Clear();
        await connection.SendAsync(DiscordIpcProtocol.EncodeSubscribe("ACTIVITY_JOIN", NextNonce()), ct);
        await connection.SendAsync(DiscordIpcProtocol.EncodeSubscribe("ACTIVITY_JOIN_REQUEST", NextNonce()), ct);

        while (_enabled && !connection.Closed.IsCompleted)
        {
            while (_acceptedUsers.TryDequeue(out var userId))
                await connection.SendAsync(DiscordIpcProtocol.EncodeAcceptJoinRequest(userId, NextNonce()), ct);

            var desired = _desired;

            if (desired != sent && System.Environment.TickCount64 >= nextSend)
            {
                await SendAsync(desired);
                sent = desired;
                nextSend = System.Environment.TickCount64 + sendIntervalMs;
            }

            await Task.WhenAny(connection.Closed, Task.Delay(PollMs, ct));
            ct.ThrowIfCancellationRequested();
        }

        // Closing the pipe clears the activity too; this makes switching the setting off immediate.
        if (sent is not null && !connection.Closed.IsCompleted)
            await SendAsync(null);

        string NextNonce() => (++nonce).ToString(System.Globalization.CultureInfo.InvariantCulture);

        Task SendAsync(DiscordPresence? presence)
        {
            var id = NextNonce();

            return connection.SendAsync(
                presence is null
                    ? DiscordIpcProtocol.EncodeClearActivity(System.Environment.ProcessId, id)
                    : DiscordIpcProtocol.EncodeSetActivity(System.Environment.ProcessId, presence, id),
                ct
            );
        }
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _loop?.Wait(TimeSpan.FromSeconds(1));
    }
}
