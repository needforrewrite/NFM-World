using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using NFMWorld.Discord;

namespace NFMWorld.Library.Test;

[TestClass]
public class DiscordPresenceTests
{
    [TestMethod]
    public void Normalize_TruncatesCleansAndDropsInvalidAssets()
    {
        var value = new DiscordPresence(
            new string('a', 300),
            "one\nline",
            "not a url",
            new string('b', 300),
            "https://example.com/image.png",
            "logo",
            new DiscordPresenceButton(new string('c', 50), "javascript:alert(1)"),
            new DiscordPresenceButton("Docs", "https://example.com/docs"),
            -1,
            "key"
        ).Normalize();

        Assert.AreEqual(128, value.Details.Length);
        Assert.AreEqual("one line", value.State);
        Assert.IsNull(value.LargeImage);
        Assert.AreEqual(128, value.LargeImageText!.Length);
        Assert.AreEqual("https://example.com/image.png", value.SmallImage);
        Assert.AreEqual("logo", value.SmallImageText);
        Assert.IsNull(value.Button1);
        Assert.AreEqual("https://example.com/docs", value.Button2!.Url);
        Assert.IsNull(value.StartTimestamp);
        Assert.AreEqual("key", value.ActivityKey);
    }

    [TestMethod]
    public void EncodeSetActivity_SerializesTheExpectedActivityShape()
    {
        var frame = DiscordIpcProtocol.EncodeSetActivity(
            42,
            new DiscordPresence(
                "Main Menu",
                "Ready",
                "https://example.com/stage.webp",
                "Stage",
                "https://example.com/logo.png",
                "NFM World",
                new DiscordPresenceButton("Discord", "https://discord.gg/test"),
                StartTimestamp: 1234
            ),
            "nonce-1"
        );

        var opcode = BitConverter.ToInt32(frame, 0);
        var length = BitConverter.ToInt32(frame, 4);
        Assert.AreEqual(DiscordIpcProtocol.FrameOpcode, opcode);
        Assert.AreEqual(frame.Length - 8, length);

        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(frame, 8, length));
        var root = document.RootElement;
        Assert.AreEqual("SET_ACTIVITY", root.GetProperty("cmd").GetString());
        Assert.AreEqual("nonce-1", root.GetProperty("nonce").GetString());
        Assert.AreEqual(42, root.GetProperty("args").GetProperty("pid").GetInt32());
        var activity = root.GetProperty("args").GetProperty("activity");
        Assert.AreEqual("Main Menu", activity.GetProperty("details").GetString());
        Assert.AreEqual("Ready", activity.GetProperty("state").GetString());
        Assert.AreEqual(1234, activity.GetProperty("timestamps").GetProperty("start").GetInt64());
        Assert.AreEqual(
            "https://example.com/stage.webp",
            activity.GetProperty("assets").GetProperty("large_image").GetString()
        );
        Assert.AreEqual(
            "https://discord.gg/test",
            activity.GetProperty("buttons")[0].GetProperty("url").GetString()
        );
    }

    [TestMethod]
    public void EncodeClearActivity_OmitsActivity()
    {
        var frame = DiscordIpcProtocol.EncodeClearActivity(7, "n");
        using var document = JsonDocument.Parse(
            Encoding.UTF8.GetString(frame, 8, BitConverter.ToInt32(frame, 4))
        );

        Assert.IsFalse(document.RootElement.GetProperty("args").TryGetProperty("activity", out _));
    }

    [TestMethod]
    public async Task Service_SendsHandshakeChangesAndClear()
    {
        var frames = new ConcurrentQueue<byte[]>();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new FakeConnection(frames, closed);
        using var service = new DiscordPresenceService(
            _ => Task.FromResult<string?>("123456789012345678"),
            _ => Task.FromResult<IDiscordIpcConnection?>(connection),
            sendIntervalMs: 0
        );
        service.Start();
        service.SetEnabled(true);
        service.SetPresence(new DiscordPresence("Main Menu", "Ready"));
        await WaitUntilAsync(() => frames.Count >= 2);

        var sent = frames.ToArray();
        Assert.AreEqual(DiscordIpcProtocol.HandshakeOpcode, BitConverter.ToInt32(sent[0], 0));
        StringAssert.Contains(Encoding.UTF8.GetString(sent[0], 8, sent[0].Length - 8), "123456789012345678");
        Assert.AreEqual(DiscordIpcProtocol.FrameOpcode, BitConverter.ToInt32(sent[1], 0));
        StringAssert.Contains(Payload(sent[1]), "Main Menu");

        service.SetPresence(new DiscordPresence("Garage", "Evil Clown"));
        await WaitUntilAsync(() => frames.Count >= 3);
        Assert.AreEqual(
            "Garage",
            JsonDocument.Parse(Payload(frames.ToArray()[2])).RootElement
                .GetProperty("args").GetProperty("activity").GetProperty("details").GetString()
        );

        service.SetEnabled(false);
        await WaitUntilAsync(() =>
            {
                var all = frames.ToArray();

                return all.Length >= 4
                       && !JsonDocument.Parse(Payload(all[^1])).RootElement
                    .GetProperty("args").TryGetProperty("activity", out _);
            }
        );
    }

    [TestMethod]
    public async Task Service_ChangesFasterThanDiscordAllows_SendsOnlyTheLatest()
    {
        var frames = new ConcurrentQueue<byte[]>();
        var connection = new FakeConnection(frames, new TaskCompletionSource());
        using var service = new DiscordPresenceService(
            _ => Task.FromResult<string?>("123456789012345678"),
            _ => Task.FromResult<IDiscordIpcConnection?>(connection),
            sendIntervalMs: 1500
        );
        service.SetPresence(new DiscordPresence("Lap 0"));
        service.SetEnabled(true);
        service.Start();
        await WaitUntilAsync(() => frames.Count == 2);

        for (var lap = 1; lap <= 4; lap++)
        {
            service.SetPresence(new DiscordPresence($"Lap {lap}"));
            await Task.Delay(100);
        }

        await WaitUntilAsync(() => frames.Count == 3);
        StringAssert.Contains(Payload(frames.Last()), "Lap 4");
    }

    [TestMethod]
    public void Service_DisposedWhileDiscordIsNotRunning_DoesNotHoldUpExit()
    {
        var tried = new ManualResetEventSlim();
        var service = new DiscordPresenceService(
            _ => Task.FromResult<string?>("123456789012345678"),
            _ =>
            {
                tried.Set();

                return Task.FromResult<IDiscordIpcConnection?>(null);
            }
        );
        service.SetEnabled(true);
        service.Start();
        Assert.IsTrue(tried.Wait(5000));

        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        service.Dispose();
        Assert.IsLessThan(900, elapsed.ElapsedMilliseconds);
    }

    [TestMethod]
    [Timeout(20_000)]
    public async Task Connection_IsReadyAfterTheHandshakeAnswerAndRepliesToPings()
    {
        var name = "nfmw-discord-test-" + Guid.NewGuid().ToString("N");
        await using var discord = new System.IO.Pipes.NamedPipeServerStream(
            name,
            System.IO.Pipes.PipeDirection.InOut,
            1,
            System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous
        );
        var pipe = new System.IO.Pipes.NamedPipeClientStream(
            ".",
            name,
            System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous
        );
        await Task.WhenAll(discord.WaitForConnectionAsync(), pipe.ConnectAsync(5000));
        await using var connection = new DiscordIpcConnection(pipe);

        // The pipe is unbuffered: the write only completes once the other end reads it.
        var sending = connection.SendAsync(DiscordIpcProtocol.EncodeHandshake("123456789012345678"), CancellationToken.None);
        var handshake = await DiscordIpcProtocol.ReadFrameAsync(discord, CancellationToken.None);
        await sending;
        Assert.AreEqual(DiscordIpcProtocol.HandshakeOpcode, handshake!.Value.Opcode);
        Assert.IsFalse(connection.Ready.IsCompleted);

        await discord.WriteAsync(DiscordIpcProtocol.EncodeFrame(1, "{\"cmd\":\"DISPATCH\",\"evt\":\"READY\"}"u8));
        await connection.Ready.WaitAsync(TimeSpan.FromSeconds(5));

        await discord.WriteAsync(DiscordIpcProtocol.EncodeFrame(DiscordIpcProtocol.PingOpcode, "hi"u8));
        var pong = await DiscordIpcProtocol.ReadFrameAsync(discord, CancellationToken.None);
        Assert.AreEqual(DiscordIpcProtocol.PongOpcode, pong!.Value.Opcode);

        await discord.WriteAsync(DiscordIpcProtocol.EncodeFrame(DiscordIpcProtocol.CloseOpcode, "{}"u8));
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task Thumbnails_AreOnlyUsedOnceTheArchiveServesThem()
    {
        var thumbnails = new DiscordThumbnails(url => url.EndsWith("offline", StringComparison.Ordinal)
            ? throw new HttpRequestException()
            : Task.FromResult(url.EndsWith("listed", StringComparison.Ordinal)));

        Assert.IsNull(thumbnails.Verified("https://a/listed"));
        Assert.IsNull(thumbnails.Verified("https://a/hidden"));
        Assert.IsNull(thumbnails.Verified("https://a/offline"));
        await WaitUntilAsync(() => thumbnails.Verified("https://a/listed") == "https://a/listed");
        Assert.IsNull(thumbnails.Verified("https://a/hidden"));
        Assert.IsNull(thumbnails.Verified("https://a/offline"));
        Assert.IsNull(thumbnails.Verified(null));
    }

    private static string Payload(byte[] frame)
        => Encoding.UTF8.GetString(frame, 8, BitConverter.ToInt32(frame, 4));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Timed out waiting for the Discord service.");

            await Task.Delay(20);
        }
    }

    private sealed class FakeConnection(ConcurrentQueue<byte[]> frames, TaskCompletionSource closed) : IDiscordIpcConnection
    {
        public Task Ready => Task.CompletedTask;
        public Task Closed => closed.Task;

        public Task SendAsync(byte[] frame, CancellationToken ct)
        {
            frames.Enqueue(frame);

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            closed.TrySetResult();

            return ValueTask.CompletedTask;
        }
    }
}
