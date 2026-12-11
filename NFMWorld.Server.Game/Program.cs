using System.Net;
using System.Text;
using TightPack;
using NFMWorldLibrary;
using NFMWorld.Gameplay;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.HttpMessages;

// A race worker is this same program started by the game master for one race.
if (args is ["--race-worker", var raceChannel])
{
    Environment.Exit(NFMWorld.Server.SharedMemory.RaceWorkerRuntime.Run(raceChannel));

    return;
}

BackendGameSparker.Load();

Logging.Info("NFMWorld Game Master starting...");

var endpoint = Environment.GetEnvironmentVariable("GM_HTTP_ENDPOINT") ?? "http://localhost:7003/";
var gamePort = ushort.Parse(Environment.GetEnvironmentVariable("GM_GAME_PORT") ?? "7002");

var keysConfig = Environment.GetEnvironmentVariable("GM_HMAC_KEYS") ?? "";
var knownKeys = HmacAuth.ParseKnownKeys(keysConfig);

if (knownKeys.Count == 0)
    Logging.Info("[GameMaster] WARNING: no HMAC keys configured.");

var webrtcOptions = WebRtcOptions.FromEnvironment();
WebRtcServerTransport? webrtcTransport = null;

if (webrtcOptions.EnabledRequested)
{
    if (!webrtcOptions.Enabled)
    {
        Logging.Error($"[GameMaster] Refusing to start: {webrtcOptions.DisabledReason}");
        Environment.Exit(1);

        return;
    }

    if (webrtcOptions.Port == gamePort)
    {
        Logging.Error("[GameMaster] GM_WEBRTC_PORT must differ from GM_GAME_PORT.");
        Environment.Exit(1);

        return;
    }

    webrtcTransport = WebRtcServerTransport.TryCreate(webrtcOptions, out var webrtcError);

    if (webrtcTransport is null)
    {
        Logging.Error($"[GameMaster] Refusing to start with WebRTC enabled but libdatachannel unavailable: {webrtcError}");
        Environment.Exit(1);

        return;
    }
}
else
{
    Logging.Info(webrtcOptions.DisabledReason is { } disabledReason
        ? $"[GameMaster] WebRTC signaling disabled: {disabledReason}"
        : "[GameMaster] WebRTC signaling disabled (set GM_WEBRTC_ENABLED=true and GM_WEBRTC_ALLOWED_ORIGINS to enable).");
}

ENet.Library.Initialize();

var enetTransport = new ENetMultiplayerServerTransport(gamePort);
IMultiplayerServerTransport transport = new MixedMultiplayerServerTransport(enetTransport, webrtcTransport);
var orchestrator = new RaceOrchestrator(transport);

if (webrtcTransport is not null)
{
    // Mandatory in production: signaling peers are only allocated for tokens this
    // orchestrator issued. Installed here, before the HTTP listener accepts any offer.
    webrtcTransport.SetJoinTokenValidator(orchestrator.IsJoinTokenValid);
    Logging
        .Info(
            $"[GameMaster] WebRTC signaling enabled (maxPeers={webrtcOptions.MaxPeers}, perToken={webrtcOptions.MaxPeersPerToken}, origins={(webrtcOptions.AllowAnyOrigin ? "*" : webrtcOptions.AllowedOrigins.Count.ToString())}, iceServers={webrtcOptions.IceServers.Length})."
        );
}

var webrtcSignaling = new WebRtcSignalingHandler(webrtcTransport, webrtcOptions, orchestrator.IsJoinTokenValid);
orchestrator.Start();

// ── HTTP server (System.Net.HttpListener) ───────────────────────────

using var http = new HttpListener();
http.Prefixes.Add(endpoint);
http.Start();

Logging.Info($"[GameMaster] Game port {gamePort}, HTTP on {endpoint}");
Logging.Info("[GameMaster] Press Ctrl+C to stop.");

var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, _) =>
{
    Logging.Info("[GameMaster] Shutting down...");
    cts.Cancel();
};

// A game's car pool may be a published archive list. CreateRace is synchronous, so the snapshot
// is loaded here and kept fresh in the background rather than fetched per request.
var contentClient = new ArchiveContentClient(
    Environment.GetEnvironmentVariable("ARCHIVE_URL") ?? ArchiveEndpoint.Url
);

try
{
    await MultiplayerCarLists.RefreshAsync(contentClient, cts.Token);
}
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
{
    Logging.Info($"[GameMaster] Could not load Archive car lists: {ex.Message}");
}

_ = Task.Run(
    async () =>
    {
        while (!cts.IsCancellationRequested)
        {
            try
            {
                await MultiplayerCarLists.RefreshAsync(contentClient, cts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Logging.Info($"[GameMaster] Could not load Archive car lists: {ex.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    },
    cts.Token
);

try
{
    while (!cts.IsCancellationRequested)
    {
        var ctx = await http.GetContextAsync().WaitAsync(cts.Token);
        _ = Task.Run(() => HandleRequestAsync(ctx, orchestrator, knownKeys, contentClient, webrtcSignaling, cts.Token));
    }
}
catch (OperationCanceledException)
{
}

http.Stop();
orchestrator.Stop();
orchestrator.Dispose();
(transport as IDisposable)?.Dispose();
ENet.Library.Deinitialize();

return;

// ── Request handler ─────────────────────────────────────────────────

static async Task HandleRequestAsync(
    HttpListenerContext ctx,
    RaceOrchestrator orchestrator,
    IReadOnlyDictionary<string, byte[]> knownKeys,
    ArchiveContentClient contentClient,
    WebRtcSignalingHandler webrtcSignaling,
    CancellationToken ct
)
{
    var req = ctx.Request;
    var res = ctx.Response;

    Logging.Info($"[GameMaster] HTTP {req.HttpMethod} {req.Url!.LocalPath} from {req.RemoteEndPoint}");

    // Unauthenticated liveness probe, so the lobby can tell a GM that recovered from one that
    // is still down. It says nothing about this host beyond "the process is serving".

    if (req.HttpMethod == "GET" && req.Url!.LocalPath == "/health")
    {
        var ok = Encoding.UTF8.GetBytes("ok");
        res.StatusCode = 200;
        res.ContentLength64 = ok.Length;
        res.OutputStream.Write(ok);
        res.Close();

        return;
    }

    // Browser WebRTC signaling comes before the protocol-version header and HMAC checks
    // below: a browser fetch carries neither the game build header nor shared keys. The
    // origin allow-list and the per-race join token in the body gate this endpoint
    // instead (see WebRtcSignalingHandler); the token is validated against the
    // orchestrator before any peer is allocated and is never logged.

    if (req.Url!.LocalPath == "/webrtc/offer")
    {
        await webrtcSignaling.HandleAsync(ctx, ct);

        return;
    }


    // The wire version is part of the request, not the body: a mismatch has to be decided
    // before the body is deserialized with a layout from another revision.

    if (req.Headers[Protocol.HeaderName] is not { } declared
        || !int.TryParse(declared, out var declaredVersion)
        || declaredVersion != Protocol.Version)
    {
        Logging.Info(
            $"[GameMaster] Refusing a request from a different game version ({(req.Headers[Protocol.HeaderName] ?? "none")} vs {Protocol.Version})"
        );
        res.StatusCode = 409;
        res.StatusDescription = $"protocol {Protocol.Version}";
        res.Close();

        return;
    }

    // Read body
    using var ms = new MemoryStream();
    req.InputStream.CopyTo(ms);
    var bodyArray = ms.ToArray();

    var authHeader = req.Headers["Authorization"];
    var error = HmacAuth.Verify(req.HttpMethod, req.Url!.LocalPath, bodyArray, authHeader, knownKeys);

    if (error is not null)
    {
        Logging.Info($"[GameMaster] Auth failed: {error}");
        res.StatusCode = 401;
        var errBytes = Encoding.UTF8.GetBytes(error);
        res.ContentLength64 = errBytes.Length;
        res.OutputStream.Write(errBytes);
        res.Close();

        return;
    }

    if (req.Url!.LocalPath == "/prepare-content")
    {
        try
        {
            var prepareParams = TightPackSerializer.Deserialize<Lobby2RaceServer_PrepareContent>(bodyArray);
            await orchestrator.PrepareContentAsync(prepareParams);
            res.StatusCode = 204;
            res.Close();
        }
        catch (Exception ex)
        {
            Logging.Info($"[GameMaster] PrepareContent failed: {ex}");
            var errBytes = Encoding.UTF8.GetBytes(ex.Message);
            res.StatusCode = 500;
            res.ContentLength64 = errBytes.Length;
            res.OutputStream.Write(errBytes);
            res.Close();
        }
    }
    else if (req.Url!.LocalPath == "/register-spectator")
    {
        try
        {
            var request = TightPackSerializer.Deserialize<Lobby2RaceServer_RegisterSpectator>(bodyArray);
            var responseBytes = TightPackSerializer.Serialize(new Lobby2RaceServer_RegisterSpectatorResponse
            {
                JoinToken = orchestrator.RegisterSpectator(request)
            });
            res.ContentType = "application/octet-stream";
            res.ContentLength64 = responseBytes.Length;
            res.OutputStream.Write(responseBytes);
            res.Close();
        }
        catch (Exception ex)
        {
            Logging.Info($"[GameMaster] RegisterSpectator failed: {ex}");
            res.StatusCode = 410;
            res.Close();
        }
    }
    else if (req.Url!.LocalPath == "/create-race")
    {
        try
        {
            var raceParams = TightPackSerializer.Deserialize<Lobby2RaceServer_CreateRace>(bodyArray);
            var match = raceParams.MatchGameplayInfo;
            if (match.Parameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName)
                ?.StartsWith(MultiplayerCarLists.RestrictionPrefix, StringComparison.Ordinal)
                == true
                && MultiplayerContentPolicy.ValidateMatch(match) is not null)
                await MultiplayerCarLists.RefreshAsync(contentClient, ct, force: true);
            var responseBytes = TightPackSerializer.Serialize(orchestrator.CreateRace(raceParams));

            res.ContentType = "application/octet-stream";
            res.ContentLength64 = responseBytes.Length;
            res.OutputStream.Write(responseBytes);
            res.Close();
        }
        catch (Exception ex)
        {
            Logging.Info($"[GameMaster] CreateRace failed: {ex}");
            var errBytes = Encoding.UTF8.GetBytes(ex.Message);
            res.StatusCode = 500;
            res.ContentLength64 = errBytes.Length;
            res.OutputStream.Write(errBytes);
            res.Close();
        }
    }
    else if (req.Url!.LocalPath == "/race-chat")
    {
        try
        {
            orchestrator.HandleLobbyChat(TightPackSerializer.Deserialize<Lobby2RaceServer_Chat>(bodyArray));
            res.StatusCode = 204;
            res.Close();
        }
        catch (Exception ex)
        {
            Logging.Info($"[GameMaster] Lobby chat relay failed: {ex.Message}");
            res.StatusCode = 410;
            res.Close();
        }
    }
    else
    {
        res.StatusCode = 404;
        res.Close();
    }
}
