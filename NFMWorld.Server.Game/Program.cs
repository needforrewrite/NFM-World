using System.Net;
using System.Text;
using TightPack;
using NFMWorldLibrary;
using NFMWorld.Gameplay;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.HttpMessages;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

// A race worker is this same program started by the game master for one race.
if (args is ["--race-worker", var raceChannel])
{
    Environment.Exit(NFMWorld.Server.SharedMemory.RaceWorkerRuntime.Run(raceChannel));

    return;
}

if (!NFMWorldLibrary.Anticheat.AnticheatRuntime.TryStartServer())
{
    Environment.Exit(1);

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
        : "[GameMaster] WebRTC signaling disabled (set GM_WEBRTC_ENABLED=true to enable).");
}

ENet.Library.Initialize();

var enetTransport = new ENetMultiplayerServerTransport(gamePort);
var transport = new MixedMultiplayerServerTransport(enetTransport, webrtcTransport);
var orchestrator = new RaceOrchestrator(transport);
enetTransport.JoinTokenById = orchestrator.FindJoinToken;
transport.GuardReported += orchestrator.LogGuardReport;

if (webrtcTransport is not null)
{
    // Mandatory in production: signaling peers are only allocated for tokens this
    // orchestrator issued. Installed here, before the HTTP listener accepts any offer.
    webrtcTransport.SetJoinTokenValidator(orchestrator.IsJoinTokenValid);
    Logging
        .Info(
            $"[GameMaster] WebRTC signaling enabled (maxPeers={webrtcOptions.MaxPeers}, perToken={webrtcOptions.MaxPeersPerToken}, iceServers={webrtcOptions.IceServers.Length})."
        );
}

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
        _ = Task.Run(() => HandleRequestAsync(ctx, orchestrator, knownKeys, contentClient, webrtcTransport, cts.Token));
    }
}
catch (OperationCanceledException)
{
}

http.Stop();
orchestrator.Stop();
orchestrator.Dispose();
transport.Dispose();
ENet.Library.Deinitialize();

return;

// ── Request handler ─────────────────────────────────────────────────

static async Task HandleRequestAsync(
    HttpListenerContext ctx,
    RaceOrchestrator orchestrator,
    IReadOnlyDictionary<string, byte[]> knownKeys,
    ArchiveContentClient contentClient,
    WebRtcServerTransport? webrtcTransport,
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

    // Read body. WebRTC offers are bounded here, before HMAC verification, so an oversize
    // lobby-relayed body is rejected without buffering it whole; other endpoints keep
    // their existing unbounded read.
    var isWebRtcOffer = req.Url!.LocalPath == "/webrtc/offer";

    if (isWebRtcOffer && req.ContentLength64 > WebRtcOptions.MaxRequestBytes)
    {
        res.StatusCode = 413;
        res.Close();

        return;
    }

    byte[] bodyArray;

    if (isWebRtcOffer)
    {
        var boundedBody = await ReadBoundedAsync(req.InputStream, WebRtcOptions.MaxRequestBytes, ct);

        if (boundedBody is null)
        {
            res.StatusCode = 413;
            res.Close();

            return;
        }

        bodyArray = boundedBody;
    }
    else
    {
        using var ms = new MemoryStream();
        req.InputStream.CopyTo(ms);
        bodyArray = ms.ToArray();
    }

    var authHeader = req.Headers["Authorization"];
    var error = HmacAuth.Verify(req.HttpMethod, req.Url!.LocalPath, bodyArray, authHeader, knownKeys, out var keyId, out _);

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

    var secret = knownKeys[keyId!];
    var path = req.Url!.LocalPath;

    if (SecureHttpBody.ParseNonce(req.Headers[SecureHttpBody.NonceHeader]) is not { } nonce
        || SecureHttpBody.OpenRequest(secret, path, nonce, bodyArray) is not { } opened)
    {
        Logging.Warning($"[GameMaster] {path} refused: its body could not be decrypted");
        res.StatusCode = 403;
        res.StatusDescription = "body could not be decrypted";
        res.Close();

        return;
    }

    bodyArray = opened;

    void WriteSealed(int status, byte[] body)
    {
        var data = SecureHttpBody.SealResponse(secret, path, nonce, status, body);
        res.StatusCode = status;
        res.ContentType = "application/octet-stream";
        res.ContentLength64 = data.Length;
        res.OutputStream.Write(data);
        res.Close();
    }

    if (isWebRtcOffer)
    {
        if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
        {
            res.Headers["Allow"] = "POST";
            res.StatusCode = 405;
            res.Close();
        }
        else
        {
            await HandleWebRtcOfferAsync(res, WriteSealed, webrtcTransport, bodyArray, ct);
        }
    }
    else if (req.Url!.LocalPath == "/prepare-content")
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
            res.StatusCode = 500;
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
            WriteSealed(200, responseBytes);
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

            WriteSealed(200, responseBytes);
        }
        catch (RaceRequestRefusedException ex)
        {
            Logging.Info($"[GameMaster] CreateRace refused: {ex.Message}");
            WriteSealed(400, Encoding.UTF8.GetBytes(ex.Message));
        }
        catch (Exception ex)
        {
            Logging.Info($"[GameMaster] CreateRace failed: {ex}");
            res.StatusCode = 500;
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
    else if (req.Url!.LocalPath == "/voice-mute")
    {
        try
        {
            var mute = TightPackSerializer.Deserialize<Lobby2RaceServer_VoiceMute>(bodyArray);
            orchestrator.HandleVoiceMuteChange(mute.MatchKey, mute.PlayerId, mute.Muted);
            res.StatusCode = 204;
            res.Close();
        }
        catch (Exception ex)
        {
            Logging.Info($"[GameMaster] Voice mute relay failed: {ex.Message}");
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

// Lobby-relayed WebRTC signaling. The lobby has already authenticated the player,
// checked entitlement to the selected race and token ownership, and signed this
// request with the shared HMAC key; the transport re-validates the join token
// against the orchestrator before allocating a peer. Join tokens and SDP bodies
// are never logged. Offer-level failures are carried in-band in the
// S2C_WebRtcAnswer Error field (HTTP 200) so the lobby can correlate them with
// the browser request that originated them; only a body that cannot be
// deserialized at all is answered with HTTP 400 here.
static async Task HandleWebRtcOfferAsync(
    HttpListenerResponse res,
    Action<int, byte[]> writeSealed,
    WebRtcServerTransport? webrtcTransport,
    byte[] bodyArray,
    CancellationToken ct
)
{
    C2S_WebRtcOffer offer;

    try
    {
        offer = TightPackSerializer.Deserialize<C2S_WebRtcOffer>(bodyArray);
    }
    catch (Exception)
    {
        WriteWebRtcAnswer(writeSealed, 400, Guid.Empty, null, "invalid request");

        return;
    }

    if (webrtcTransport is null)
    {
        WriteWebRtcAnswer(writeSealed, 200, offer.RequestId, null, "webrtc signaling is disabled");

        return;
    }

    if (offer.JoinToken == Guid.Empty)
    {
        WriteWebRtcAnswer(writeSealed, 200, offer.RequestId, null, "invalid token");

        return;
    }

    try
    {
        Logging.Info("[GameMaster] WebRTC offer relayed by the lobby.");
        var result = await webrtcTransport.AcceptOfferAsync(offer.JoinToken, offer.Sdp, ct);
        (string? Sdp, string? Error) answer = result.Status switch
        {
            WebRtcOfferStatus.Success when !string.IsNullOrEmpty(result.AnswerSdp) => (result.AnswerSdp, null),
            WebRtcOfferStatus.Success => (null, "webrtc unavailable"),
            WebRtcOfferStatus.InvalidToken => (null, "invalid token"),
            WebRtcOfferStatus.TooManyPeers => (null, "too many peers"),
            WebRtcOfferStatus.TokenAlreadyConnected => (null, "token already connected"),
            WebRtcOfferStatus.InvalidOffer => (null, "invalid offer"),
            WebRtcOfferStatus.TimedOut => (null, "signaling timed out"),
            WebRtcOfferStatus.Disabled => (null, "webrtc signaling is disabled"),
            _ => (null, "webrtc unavailable"),
        };
        WriteWebRtcAnswer(writeSealed, 200, offer.RequestId, answer.Sdp, answer.Error);
    }
    catch (OperationCanceledException)
    {
        try
        {
            res.Abort();
        }
        catch (Exception)
        {
        }
    }
    catch (Exception ex)
    {
        Logging.Error($"[GameMaster] WebRTC offer relay failed: {ex}");

        try
        {
            WriteWebRtcAnswer(writeSealed, 200, offer.RequestId, null, "webrtc signaling failed");
        }
        catch (Exception)
        {
        }
    }
}

static void WriteWebRtcAnswer(Action<int, byte[]> writeSealed, int statusCode, Guid requestId, string? sdp, string? error)
    => writeSealed(
        statusCode,
        TightPackSerializer.Serialize(new S2C_WebRtcAnswer { RequestId = requestId, Sdp = sdp, Error = error })
    );

static async Task<byte[]?> ReadBoundedAsync(Stream input, int maxBytes, CancellationToken ct)
{
    using var ms = new MemoryStream();
    var buffer = new byte[8192];
    int read;

    while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
    {
        if (ms.Length + read > maxBytes)
            return null;
        ms.Write(buffer, 0, read);
    }

    return ms.ToArray();
}
