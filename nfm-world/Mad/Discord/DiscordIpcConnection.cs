using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using NFMWorldLibrary;

namespace NFMWorld.Discord;

internal sealed class DiscordIpcConnection : IDiscordIpcConnection
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DiscordIpcConnection(Stream stream)
    {
        _stream = stream;
        Closed = Task.Run(ReadLoopAsync);
    }

    public Action<DiscordEvent>? EventReceived { get; set; }
    public Task Ready => _ready.Task;
    public Task Closed { get; }

    public async Task SendAsync(byte[] frame, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);

        try
        {
            await _stream.WriteAsync(frame, ct);
            await _stream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await DiscordIpcProtocol.ReadFrameAsync(_stream, _cancellation.Token) is { } frame)
            {
                switch (frame.Opcode)
                {
                    case DiscordIpcProtocol.PingOpcode:
                        await SendAsync(
                            DiscordIpcProtocol.EncodeFrame(DiscordIpcProtocol.PongOpcode, frame.Payload),
                            _cancellation.Token
                        );

                        break;
                    case DiscordIpcProtocol.CloseOpcode:
                        Logging.Debug($"[Discord] Closed: {System.Text.Encoding.UTF8.GetString(frame.Payload)}");

                        return;
                    case DiscordIpcProtocol.FrameOpcode:
                        Receive(frame.Payload);

                        break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or JsonException)
        {
        }
    }

    private void Receive(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);

        if (!document.RootElement.TryGetProperty("evt", out var evt) || evt.ValueKind != JsonValueKind.String)
            return;

        if (evt.ValueEquals("READY"))
            _ready.TrySetResult();
        else if (evt.ValueEquals("ERROR"))
            Logging.Debug($"[Discord] Rejected: {document.RootElement}");
        else if (DiscordIpcProtocol.DecodeEvent(document.RootElement) is { } received)
            EventReceived?.Invoke(received);
    }

    public async ValueTask DisposeAsync()
    {
        await _cancellation.CancelAsync();
        await _stream.DisposeAsync();
        await Closed;
    }
}

internal static class DiscordIpcTransport
{
    /// <summary>Connects to the first running Discord client, or returns null.</summary>
    public static async Task<IDiscordIpcConnection?> ConnectAsync(CancellationToken ct)
    {
        foreach (var path in Candidates())
        {
            try
            {
                return new DiscordIpcConnection(
                    OperatingSystem.IsWindows() ? await OpenPipeAsync(path, ct) : await OpenSocketAsync(path, ct)
                );
            }
            catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }

    private static async Task<Stream> OpenPipeAsync(string name, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);

        try
        {
            // Zero tries once; a longer timeout polls for a pipe that does not exist.
            await pipe.ConnectAsync(0, ct);

            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();

            throw;
        }
    }

    private static async Task<Stream> OpenSocketAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(null, path);

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();

            throw;
        }
    }

    private static IEnumerable<string> Candidates()
    {
        var names = Enumerable.Range(0, 10).Select(i => $"discord-ipc-{i}");

        if (OperatingSystem.IsWindows())
            return names;

        // Flatpak and snap builds put the socket in a folder of their own.
        string[] folders = ["", "app/com.discordapp.Discord", "app/com.discordapp.DiscordCanary", "snap.discord"];

        return new[] { "XDG_RUNTIME_DIR", "TMPDIR", "TMP", "TEMP" }.Select(System.Environment.GetEnvironmentVariable)
            .Append("/tmp")
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct()
            .SelectMany(root => folders.SelectMany(folder => names.Select(name => Path.Combine(root!, folder, name))));
    }
}
