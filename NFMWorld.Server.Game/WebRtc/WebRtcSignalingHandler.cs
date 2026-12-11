using System.Net;
using System.Text;
using System.Text.Json;

namespace NFMWorldLibrary.Multiplayer;

// HTTP handling for POST /webrtc/offer, kept separate from Program.cs so it can be hosted
// standalone: a loopback harness needs only an HttpListener, this handler, a
// WebRtcServerTransport and a token validator. Production wiring in Program.cs always
// passes RaceOrchestrator.IsJoinTokenValid and the real transport; the transport
// re-validates the token before allocating a peer, so this handler's check is defense in
// depth and never the only gate. Join tokens and SDP bodies are never logged.
//
// Contract: request JSON {"sdp":"offer SDP text","token":"join token Guid"}; success
// response JSON {"sdp":"answer SDP text"}. The public endpoint is HTTPS terminated at the
// proxy in front of the GM (see WebRtcOptions); CORS answers browser preflights only for
// allow-listed origins, and every other origin is rejected before the body is read.
public sealed class WebRtcSignalingHandler
{
    private readonly WebRtcServerTransport? _transport;
    private readonly WebRtcOptions _options;
    private readonly Func<Guid, bool> _validateJoinToken;

    public WebRtcSignalingHandler(WebRtcServerTransport? transport, WebRtcOptions options, Func<Guid, bool> validateJoinToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(validateJoinToken);
        _transport = transport;
        _options = options;
        _validateJoinToken = validateJoinToken;
    }

    public async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct = default)
    {
        var req = ctx.Request;
        var res = ctx.Response;

        try
        {
            var origin = req.Headers["Origin"];

            if (!_options.IsOriginAllowed(origin))
            {
                Logging
                    .Warning(
                        $"[GameMaster] WebRTC signaling rejected a request with origin '{origin ?? "(missing)"}' from {req.RemoteEndPoint}."
                    );
                WriteText(res, 403, "forbidden origin");

                return;
            }

            AddCorsHeaders(res, origin!);

            if (string.Equals(req.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                res.StatusCode = 204;
                res.Close();

                return;
            }

            if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                res.Headers["Allow"] = "POST, OPTIONS";
                WriteText(res, 405, "method not allowed");

                return;
            }

            if (_transport is null)
            {
                WriteText(res, 503, "webrtc signaling is disabled");

                return;
            }

            if (req.ContentLength64 > WebRtcOptions.MaxRequestBytes)
            {
                WriteText(res, 413, "request too large");

                return;
            }

            var body = await ReadBoundedAsync(req.InputStream, WebRtcOptions.MaxRequestBytes, ct).ConfigureAwait(false);

            if (body is null)
            {
                WriteText(res, 413, "request too large");

                return;
            }

            if (!TryParseOffer(body, out var offerSdp, out var joinToken))
            {
                WriteText(res, 400, "invalid request");

                return;
            }

            if (!_validateJoinToken(joinToken))
            {
                Logging.Warning($"[GameMaster] WebRTC signaling rejected an invalid join token from {req.RemoteEndPoint}.");
                WriteText(res, 403, "invalid token");

                return;
            }

            Logging.Info($"[GameMaster] WebRTC offer from {req.RemoteEndPoint} (origin {origin}).");
            var result = await _transport.AcceptOfferAsync(joinToken, offerSdp, ct).ConfigureAwait(false);

            switch (result.Status)
            {
                case WebRtcOfferStatus.Success:
                    var responseBytes = JsonSerializer.SerializeToUtf8Bytes(new { sdp = result.AnswerSdp });
                    res.StatusCode = 200;
                    res.ContentType = "application/json";
                    res.ContentLength64 = responseBytes.Length;
                    await res.OutputStream.WriteAsync(responseBytes, ct).ConfigureAwait(false);
                    res.Close();

                    break;
                case WebRtcOfferStatus.InvalidToken:
                    WriteText(res, 403, "invalid token");

                    break;
                case WebRtcOfferStatus.TooManyPeers:
                    WriteText(res, 503, "too many peers");

                    break;
                case WebRtcOfferStatus.TokenAlreadyConnected:
                    WriteText(res, 409, "token already connected");

                    break;
                case WebRtcOfferStatus.InvalidOffer:
                    WriteText(res, 400, "invalid offer");

                    break;
                case WebRtcOfferStatus.TimedOut:
                    WriteText(res, 504, "signaling timed out");

                    break;
                case WebRtcOfferStatus.Disabled:
                    WriteText(res, 503, "webrtc signaling is disabled");

                    break;
                default:
                    WriteText(res, 503, "webrtc unavailable");

                    break;
            }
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
            Logging.Error($"[GameMaster] WebRTC signaling failed: {ex}");

            try
            {
                WriteText(res, 500, "signaling failed");
            }
            catch (Exception)
            {
            }
        }
    }

    private static bool TryParseOffer(byte[] body, out string offerSdp, out Guid joinToken)
    {
        offerSdp = "";
        joinToken = Guid.Empty;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("sdp", out var sdpElement)
                || sdpElement.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("token", out var tokenElement)
                || tokenElement.ValueKind != JsonValueKind.String)
                return false;
            offerSdp = sdpElement.GetString() ?? "";

            return Guid.TryParse(tokenElement.GetString(), out joinToken) && joinToken != Guid.Empty;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<byte[]?> ReadBoundedAsync(Stream input, int maxBytes, CancellationToken ct)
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

    private static void AddCorsHeaders(HttpListenerResponse res, string origin)
    {
        res.Headers["Access-Control-Allow-Origin"] = origin;
        res.Headers["Vary"] = "Origin";
        res.Headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
        res.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        res.Headers["Access-Control-Max-Age"] = "600";
    }

    private static void WriteText(HttpListenerResponse res, int statusCode, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        res.StatusCode = statusCode;
        res.ContentType = "text/plain; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        res.OutputStream.Write(bytes, 0, bytes.Length);
        res.Close();
    }
}
