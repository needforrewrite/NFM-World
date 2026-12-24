using System.Net;
using System.Net.Http.Headers;
using System.Text;
using TightPack;
using NFMWorldLibrary.Multiplayer.HttpMessages;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Sends authenticated HTTP requests from the Lobby to a Game Master instance.
/// Uses HMAC-SHA256 request signing — both sides share a secret key.
/// </summary>
public class GameMasterHttpClient
{
    private readonly HttpClient _httpClient;
    private readonly HttpClient _contentHttpClient;
    private readonly string _keyId;
    private readonly byte[] _secretKey;

    /// <summary>
    /// Declared on every request, so a game master built from another revision refuses the call
    /// instead of deserializing the body with a layout it does not share.
    /// </summary>
    private readonly string _protocolVersion = Protocol.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// Upper bound for one relayed signaling payload; the lobby WebSocket itself carries at most 64 KiB per message.
    private const int MaxWebRtcPayloadBytes = 64 * 1024;
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    public GameMasterHttpClient(string keyId, string secretKeyBase64)
    {
        _keyId = keyId;
        _secretKey = Convert.FromBase64String(secretKeyBase64);
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // Asset downloads get their own window: a cold stage on a slow link is not a race
        // creation failure, and must not eat the create-race timeout.
        _contentHttpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    }

    /// <summary>
    /// Sends one encrypted, signed call and opens the answer. Statuses the game master answers before it
    /// can decrypt anything come back with an empty body.
    /// </summary>
    private async Task<(HttpStatusCode Status, byte[] Body)> SendAsync(
        ResolvedGameMaster master,
        string path,
        byte[] body,
        HttpClient? client = null,
        int maxResponseBytes = MaxResponseBytes,
        CancellationToken ct = default
    )
    {
        var nonce = SecureHttpBody.NewNonce();
        var sealedBody = SecureHttpBody.SealRequest(_secretKey, path, nonce, body);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(master.HttpEndpoint, path))
        {
            Content = new ByteArrayContent(sealedBody)
        };
        httpRequest.Headers.Add("Authorization", HmacAuth.Sign("POST", path, sealedBody, _keyId, _secretKey));
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Headers.Add(SecureHttpBody.NonceHeader, Convert.ToBase64String(nonce));
        httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await (client ?? _httpClient).SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        EnsureProtocolAccepted(response);

        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.BadRequest))
            return (response.StatusCode, []);

        var data = await ReadBoundedAsync(response.Content, maxResponseBytes, ct);

        return SecureHttpBody.OpenResponse(_secretKey, path, nonce, (int)response.StatusCode, data) is { } opened
            ? (response.StatusCode, opened)
            : throw new InvalidOperationException($"The game master's answer to {path} could not be verified.");
    }

    private static byte[] RequireOk(string path, (HttpStatusCode Status, byte[] Body) response)
        => response.Status switch
        {
            HttpStatusCode.OK or HttpStatusCode.NoContent => response.Body,
            HttpStatusCode.BadRequest => throw new InvalidOperationException(
                $"The game master refused {path}: {Encoding.UTF8.GetString(response.Body)}"
            ),
            _ => throw new HttpRequestException(
                $"The game master answered {path} with {(int)response.Status}.",
                null,
                response.Status
            )
        };

    public async Task PrepareContentAsync(ResolvedGameMaster master, Lobby2RaceServer_PrepareContent request)
    {
        const string path = "/prepare-content";
        Console.WriteLine($"[Lobby→GM] POST {new Uri(master.HttpEndpoint, path)}");
        RequireOk(path, await SendAsync(master, path, TightPackSerializer.Serialize(request), _contentHttpClient));
    }

    public async Task<Lobby2RaceServer_CreateRaceResponse> CreateRaceAsync(
        ResolvedGameMaster master,
        Lobby2RaceServer_CreateRace request
    )
    {
        const string path = "/create-race";
        Console.WriteLine($"[Lobby→GM] POST {new Uri(master.HttpEndpoint, path)}");
        var response = await SendAsync(master, path, TightPackSerializer.Serialize(request));

        if (response.Status == HttpStatusCode.BadRequest)
        {
            var refusal = Encoding.UTF8.GetString(response.Body);

            throw new RaceRequestRefusedException(
                string.IsNullOrWhiteSpace(refusal) ? "The game master refused the race request." : refusal
            );
        }

        return TightPackSerializer.Deserialize<Lobby2RaceServer_CreateRaceResponse>(RequireOk(path, response));
    }

    /// <summary>
    /// Turns a version refusal into a message that names it. A plain status code would surface
    /// as "the race could not start" and point at the wrong server.
    /// </summary>
    private static void EnsureProtocolAccepted(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Conflict)
            return;

        throw new InvalidOperationException(
            $"The Game Master uses a different protocol version ({response.ReasonPhrase}); this lobby uses protocol v{Protocol.Version}. Update the server and try again."
        );
    }

    /// Forwards one browser WebRTC offer to the selected game master and returns its answer.
    public async Task<S2C_WebRtcAnswer> SendWebRtcOfferAsync(
        ResolvedGameMaster master,
        C2S_WebRtcOffer offer,
        CancellationToken ct = default
    )
    {
        var body = TightPackSerializer.Serialize(offer);

        if (body.Length > MaxWebRtcPayloadBytes)
            throw new InvalidOperationException("WebRTC offer is too large.");

        const string path = "/webrtc/offer";
        var response = await SendAsync(master, path, body, maxResponseBytes: MaxWebRtcPayloadBytes, ct: ct);

        if (response.Status == HttpStatusCode.RequestEntityTooLarge)
            return new S2C_WebRtcAnswer { RequestId = offer.RequestId, Sdp = null, Error = "request too large" };

        // A refusal carries its reason in the answer itself.
        return TightPackSerializer.Deserialize<S2C_WebRtcAnswer>(
            response.Status == HttpStatusCode.BadRequest ? response.Body : RequireOk(path, response)
        );
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;

        while ((read = await stream.ReadAsync(chunk.AsMemory(), ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new InvalidOperationException("Game master response is too large.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }

        return buffer.ToArray();
    }

    public async Task<Guid> RegisterSpectatorAsync(ResolvedGameMaster master, Lobby2RaceServer_RegisterSpectator request)
    {
        const string path = "/register-spectator";
        var response = RequireOk(path, await SendAsync(master, path, TightPackSerializer.Serialize(request)));

        return TightPackSerializer.Deserialize<Lobby2RaceServer_RegisterSpectatorResponse>(response).JoinToken;
    }

    /// <summary>
    /// Forwards one match-lobby line to the running race. A failure is only a lost chat line,
    /// so the caller does not wait on it.
    /// </summary>
    public async Task SendChatAsync(ResolvedGameMaster master, Lobby2RaceServer_Chat chat)
        => RequireOk("/race-chat", await SendAsync(master, "/race-chat", TightPackSerializer.Serialize(chat)));

    public async Task PostVoiceMuteAsync(ResolvedGameMaster master, Lobby2RaceServer_VoiceMute mute)
        => RequireOk("/voice-mute", await SendAsync(master, "/voice-mute", TightPackSerializer.Serialize(mute)));

    public async Task NotifyRaceEndedAsync(ResolvedGameMaster master, RaceServer2Lobby_RaceResults results)
        => RequireOk("/race-ended", await SendAsync(master, "/race-ended", TightPackSerializer.Serialize(results)));
}
