using System.Net;
using System.Net.Http.Headers;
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

    public GameMasterHttpClient(string keyId, string secretKeyBase64)
    {
        _keyId = keyId;
        _secretKey = Convert.FromBase64String(secretKeyBase64);
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // Asset downloads get their own window: a cold stage on a slow link is not a race
        // creation failure, and must not eat the create-race timeout.
        _contentHttpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    }

    public async Task PrepareContentAsync(
        ResolvedGameMaster master,
        Lobby2RaceServer_PrepareContent request
    )
    {
        var body = TightPackSerializer.Serialize(request);
        var authHeader = HmacAuth.Sign("POST", "/prepare-content", body, _keyId, _secretKey);

        var requestUri = new Uri(master.HttpEndpoint, "/prepare-content");
        Console.WriteLine($"[Lobby→GM] POST {requestUri}");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", authHeader);
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType =
            new MediaTypeHeaderValue("application/octet-stream");

        using var response = await _contentHttpClient.SendAsync(httpRequest);
        EnsureProtocolAccepted(response);
        response.EnsureSuccessStatusCode();
    }

    public async Task<Lobby2RaceServer_CreateRaceResponse> CreateRaceAsync(
        ResolvedGameMaster master,
        Lobby2RaceServer_CreateRace request
    )
    {
        var body = TightPackSerializer.Serialize(request);
        var authHeader = HmacAuth.Sign("POST", "/create-race", body, _keyId, _secretKey);

        var requestUri = new Uri(master.HttpEndpoint, "/create-race");
        Console.WriteLine($"[Lobby→GM] POST {requestUri}");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", authHeader);
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType =
            new MediaTypeHeaderValue("application/octet-stream");

        using var response = await _httpClient.SendAsync(httpRequest);
        EnsureProtocolAccepted(response);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var refusal = await response.Content.ReadAsStringAsync();

            throw new RaceRequestRefusedException(
                string.IsNullOrWhiteSpace(refusal) ? "The game master refused the race request." : refusal
            );
        }

        response.EnsureSuccessStatusCode();

        var responseBytes = await response.Content.ReadAsByteArrayAsync();

        return TightPackSerializer.Deserialize<Lobby2RaceServer_CreateRaceResponse>(responseBytes);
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
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(master.HttpEndpoint, path))
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", HmacAuth.Sign("POST", path, body, _keyId, _secretKey));
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _httpClient.SendAsync(httpRequest, ct);
        EnsureProtocolAccepted(response);
        var responseBytes = await ReadBoundedAsync(response.Content, MaxWebRtcPayloadBytes, ct);
        if (!response.IsSuccessStatusCode
            && response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge))
            response.EnsureSuccessStatusCode();

        return TightPackSerializer.Deserialize<S2C_WebRtcAnswer>(responseBytes);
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
        var body = TightPackSerializer.Serialize(request);
        const string path = "/register-spectator";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(master.HttpEndpoint, path))
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", HmacAuth.Sign("POST", path, body, _keyId, _secretKey));
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _httpClient.SendAsync(httpRequest);
        EnsureProtocolAccepted(response);
        response.EnsureSuccessStatusCode();

        return TightPackSerializer.Deserialize<Lobby2RaceServer_RegisterSpectatorResponse>(
            await response.Content.ReadAsByteArrayAsync()
        ).JoinToken;
    }

    /// <summary>
    /// Forwards one match-lobby line to the running race. A failure is only a lost chat line,
    /// so the caller does not wait on it.
    /// </summary>
    public async Task SendChatAsync(ResolvedGameMaster master, Lobby2RaceServer_Chat chat)
    {
        var body = TightPackSerializer.Serialize(chat);
        const string path = "/race-chat";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(master.HttpEndpoint, path))
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", HmacAuth.Sign("POST", path, body, _keyId, _secretKey));
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _httpClient.SendAsync(httpRequest);
        EnsureProtocolAccepted(response);
        response.EnsureSuccessStatusCode();
    }

    public async Task PostVoiceMuteAsync(ResolvedGameMaster master, Lobby2RaceServer_VoiceMute mute)
    {
        var body = TightPackSerializer.Serialize(mute);
        const string path = "/voice-mute";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(master.HttpEndpoint, path))
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", HmacAuth.Sign("POST", path, body, _keyId, _secretKey));
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await _httpClient.SendAsync(httpRequest);
        EnsureProtocolAccepted(response);
        response.EnsureSuccessStatusCode();
    }

    public async Task NotifyRaceEndedAsync(
        ResolvedGameMaster master,
        RaceServer2Lobby_RaceResults results
    )
    {
        var body = TightPackSerializer.Serialize(results);
        var authHeader = HmacAuth.Sign("POST", "/race-ended", body, _keyId, _secretKey);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(master.HttpEndpoint, "/race-ended")
        )
        {
            Content = new ByteArrayContent(body)
        };
        httpRequest.Headers.Add("Authorization", authHeader);
        httpRequest.Headers.Add(Protocol.HeaderName, _protocolVersion);
        httpRequest.Content.Headers.ContentType =
            new MediaTypeHeaderValue("application/octet-stream");

        using var response = await _httpClient.SendAsync(httpRequest);
        response.EnsureSuccessStatusCode();
    }
}
