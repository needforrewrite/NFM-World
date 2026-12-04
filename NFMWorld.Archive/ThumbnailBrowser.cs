using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;

namespace NFMWorld.Archive;

internal sealed class ThumbnailBrowser : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private DirectoryInfo? _profile;
    private Process? _process;
    private Uri? _debugHost;
    private string? _tabId;
    private int _nextId;

    public static async Task<ThumbnailBrowser> StartAsync(ArchiveOptions options, CancellationToken ct)
    {
        var browser = new ThumbnailBrowser();

        try
        {
            await browser.ConnectAsync(options, ct);

            return browser;
        }
        catch
        {
            await browser.DisposeAsync();

            throw;
        }
    }

    private async Task ConnectAsync(ArchiveOptions options, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;

        if (string.IsNullOrWhiteSpace(options.ThumbnailBrowserEndpoint))
        {
            _debugHost = await LaunchAsync(options.ThumbnailBrowserPath!, token);
        }
        else if (Uri.TryCreate(options.ThumbnailBrowserEndpoint, UriKind.Absolute, out var host)
                 && host.Scheme == "http"
                 && host.IsLoopback)
        {
            _debugHost = host;
        }
        else
        {
            throw new InvalidOperationException("The thumbnail browser endpoint must be loopback HTTP.");
        }

        using var http = LocalHttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_debugHost, "/json/new?about:blank"));
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var tab = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        _tabId = tab.RootElement.GetProperty("id").GetString();

        if (_tabId is not { Length: 32 } || !_tabId.All(Uri.IsHexDigit))
            throw new IOException("Chromium returned an invalid thumbnail tab identifier.");

        using var activated = await http.GetAsync(new Uri(_debugHost, $"/json/activate/{_tabId}"), token);
        var socket = new UriBuilder(_debugHost) { Scheme = "ws", Path = $"/devtools/page/{_tabId}" };
        await _socket.ConnectAsync(socket.Uri, token);
        await EvaluateAsync(Renderer, token);
    }

    private static HttpClient LocalHttpClient() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });

    private async Task<Uri> LaunchAsync(string executable, CancellationToken token)
    {
        _profile = Directory.CreateTempSubdirectory("nfmw-thumbnail-");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _profile.FullName
        };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "PATHEXT", "SystemRoot", "windir", "TEMP", "TMP", "HOME", "USERPROFILE" })
            if (Environment.GetEnvironmentVariable(name) is { } value)
                start.Environment[name] = value;

        foreach (var argument in new[]
                 {
                     "--headless=new", "--remote-debugging-port=0", "--remote-debugging-address=127.0.0.1",
                     "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
                     "--disable-dev-shm-usage", "--use-angle=swiftshader", "--enable-unsafe-swiftshader",
                     $"--user-data-dir={_profile.FullName}"
                 })
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add("about:blank");

        _process = Process.Start(start) ?? throw new IOException("Could not start Chromium.");
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();

        var portFile = Path.Combine(_profile.FullName, "DevToolsActivePort");
        while (!File.Exists(portFile) && !_process.HasExited)
            await Task.Delay(100, token);

        if (_process.HasExited)
            throw new IOException($"Chromium exited with code {_process.ExitCode}.");

        var lines = await File.ReadAllLinesAsync(portFile, token);
        var port = int.Parse(lines[0], CultureInfo.InvariantCulture);

        return new Uri($"http://127.0.0.1:{port}/");
    }

    public async Task<(byte[]? Image, int StageRevision)> RenderAsync(AssetPreview.PreviewRequest preview, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(70));
        var args = JsonSerializer.Serialize(new
        {
            url = preview.Url + "&thumbnail=1",
            hash = preview.Hash,
            mode = preview.Mode,
            archive = preview.ArchiveUrl
        });
        var result = await EvaluateAsync($"captureArchiveThumbnail({args})", timeout.Token);
        var status = result.GetProperty("status").GetString();

        if (status == "unavailable")
            throw new IOException("The browser preview did not start in thumbnail mode.");

        if (status != "ok")

            return (null, 0);

        var revision = result.GetProperty("stageRevision").GetInt32();
        var encoded = result.GetProperty("webp").GetString()!;

        return (Convert.FromBase64String(encoded), revision);
    }

    private async Task<JsonElement> EvaluateAsync(string expression, CancellationToken ct)
    {
        var id = ++_nextId;
        var request = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id,
            method = "Runtime.evaluate",
            @params = new { expression, awaitPromise = true, returnByValue = true }
        });
        await _socket.SendAsync(request.AsMemory(), WebSocketMessageType.Text, true, ct);

        while (true)
        {
            var message = new ArrayBufferWriter<byte>();
            ValueWebSocketReceiveResult read;

            do
            {
                read = await _socket.ReceiveAsync(message.GetMemory(8192), ct);

                if (read.MessageType == WebSocketMessageType.Close)
                    throw new IOException("Chromium closed the thumbnail session.");
                message.Advance(read.Count);

                if (message.WrittenCount > 256 * 1024)
                    throw new IOException("Chromium returned an oversized thumbnail response.");
            } while (!read.EndOfMessage);

            using var response = JsonDocument.Parse(message.WrittenMemory);
            var root = response.RootElement;

            if (!root.TryGetProperty("id", out var responseId) || responseId.GetInt32() != id)

                continue;

            if (root.TryGetProperty("error", out _)
                || !root.TryGetProperty("result", out var result)
                || result.TryGetProperty("exceptionDetails", out _))
                throw new IOException("Chromium could not evaluate the thumbnail capture.");

            return result.GetProperty("result").GetProperty("value").Clone();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _socket.Dispose();

        if (_process is null && _tabId is { } tabId && _debugHost is { } host)
        {
            try
            {
                using var http = LocalHttpClient();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var response = await http.GetAsync(new Uri(host, $"/json/close/{tabId}"), timeout.Token);
            }
            catch (HttpRequestException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_process is { } process)
        {
            using (process)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    }
                }
                catch (InvalidOperationException)
                {
                }
                catch (TimeoutException)
                {
                }
            }
        }

        try
        {
            _profile?.Delete(recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private const string Renderer = """
                                    (() => {
                                        let frame;
                                        let active;
                                        let ready = false;
                                        let previewOrigin;
                                        const retryDelays = [150, 400, 850];

                                        const finish = (job, result) => {
                                            if (active !== job) return;
                                            clearTimeout(job.timer);
                                            active = null;
                                            job.resolve(result);
                                        };

                                        const requestFrame = ({ hash, mode, archive }) =>
                                            frame.contentWindow.postMessage({ type: 'preview', hash, mode, archive }, previewOrigin);

                                        function hasScene(ctx, canvas, stage) {
                                            const width = stage ? Math.floor(canvas.width * 0.6) : canvas.width;
                                            const pixels = new Uint32Array(ctx.getImageData(0, 0, width, canvas.height).data.buffer);
                                            for (let y = 0; y < canvas.height; y += 5) {
                                                for (let x = 0; x < width; x += 5) {
                                                    if (pixels[y * width + x] !== pixels[0]) return true;
                                                }
                                            }
                                            return false;
                                        }

                                        addEventListener('message', async event => {
                                            const job = active;
                                            if (!job || event.source !== frame?.contentWindow || event.origin !== previewOrigin) return;
                                            const data = event.data;
                                            if (data?.type === 'ready') {
                                                finish(job, { status: 'unavailable' });
                                                return;
                                            }
                                            if (data?.type === 'thumbnail-ready') {
                                                ready = true;
                                                return;
                                            }
                                            if (data?.type !== 'thumbnail' || data.hash !== job.hash) return;
                                            if (!(data.image instanceof Blob) || !data.image.size) {
                                                finish(job, { status: 'failed' });
                                                return;
                                            }

                                            try {
                                                const bitmap = await createImageBitmap(data.image);
                                                const canvas = document.createElement('canvas');
                                                canvas.width = 480;
                                                canvas.height = 270;
                                                const ctx = canvas.getContext('2d');
                                                ctx.imageSmoothingQuality = 'high';
                                                ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
                                                bitmap.close();
                                                if (!hasScene(ctx, canvas, job.mode === 'stage')) {
                                                    const delay = retryDelays[job.attempt++];
                                                    if (delay !== undefined) {
                                                        setTimeout(() => { if (active === job) requestFrame(job); }, delay);
                                                        return;
                                                    }
                                                    throw new Error('Empty frame');
                                                }
                                                let uri = canvas.toDataURL('image/webp', 0.82);
                                                if (uri.length > 87000) uri = canvas.toDataURL('image/webp', 0.65);
                                                if (!uri.startsWith('data:image/webp;base64,') || uri.length > 87400)
                                                    throw new Error('Unsupported thumbnail image');
                                                finish(job, {
                                                    status: 'ok', stageRevision: Number.isInteger(data.stageRevision) ? data.stageRevision : 1,
                                                    webp: uri.slice('data:image/webp;base64,'.length)
                                                });
                                            } catch {
                                                finish(job, { status: 'failed' });
                                            }
                                        });

                                        globalThis.captureArchiveThumbnail = args => new Promise(resolve => {
                                            const job = active = { ...args, resolve, attempt: 0 };
                                            const url = new URL(job.url);
                                            if (frame && previewOrigin === url.origin) {
                                                requestFrame(job);
                                            } else {
                                                ready = false;
                                                frame?.remove();
                                                frame = document.createElement('iframe');
                                                frame.width = 640;
                                                frame.height = 360;
                                                previewOrigin = url.origin;
                                                frame.src = url.href;
                                                document.body.append(frame);
                                            }
                                            job.timer = setTimeout(() => {
                                                const status = ready ? 'failed' : 'unavailable';
                                                frame?.remove();
                                                frame = null;
                                                ready = false;
                                                finish(job, { status });
                                            }, ready ? 25000 : 60000);
                                        });
                                        return true;
                                    })()
                                    """;
}
