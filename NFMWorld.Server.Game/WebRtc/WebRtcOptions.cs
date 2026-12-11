using Maxine.DataChannel;

namespace NFMWorldLibrary.Multiplayer;

// Configuration for the browser WebRTC signaling endpoint and server transport.
// Environment variables (all optional unless noted):
//   GM_WEBRTC_ENABLED=true          required to enable; otherwise signaling stays disabled and ENet is unchanged
//   GM_WEBRTC_ALLOWED_ORIGINS       comma-separated browser origins, e.g. https://play.example.com (required when enabled; "*" allows any well-formed origin)
//   GM_WEBRTC_ICE_SERVERS           comma-separated stun:/turn:/turns: URIs passed to libdatachannel (TURN credentials belong here, never in logs)
//   GM_WEBRTC_PORT                  shared ICE UDP port (default 7004)
//   GM_WEBRTC_NATIVE_PATH           explicit path to libdatachannel 0.25.0 (datachannel.dll / libdatachannel.so); otherwise the native loader default search is used
//   GM_WEBRTC_MAX_PEERS             global cap on simultaneous WebRTC peers, pending and connected (default 64, clamped 1..4096)
//   GM_WEBRTC_MAX_PEERS_PER_TOKEN   simultaneous peers per join token before a pending peer is displaced by a reconnect (default 1, clamped 1..8)
//   GM_WEBRTC_SIGNALING_TIMEOUT_SECONDS  budget for the answer plus ICE gathering (default 10, clamped 1..60)
//   GM_WEBRTC_CONNECT_TIMEOUT_SECONDS    budget from peer allocation until both data channels are open (default 30, clamped 5..300)
// The public signaling URL is https://host/webrtc/offer terminated at the HTTPS proxy in front of the GM; the GM itself may speak plain HTTP behind it.
public sealed class WebRtcOptions
{
    // Hard cap for one signaling request body. A browser SDP offer with full ICE candidates is a few KB.
    public const int MaxRequestBytes = 64 * 1024;

    public bool Enabled { get; set; }
    public bool EnabledRequested { get; set; }
    public string? DisabledReason { get; set; }
    public string? NativePath { get; set; }
    public string[] IceServers { get; set; } = Array.Empty<string>();
    public ushort Port { get; set; } = 7004;
    public IReadOnlySet<string> AllowedOrigins { get; set; } = new HashSet<string>(StringComparer.Ordinal);
    public bool AllowAnyOrigin { get; set; }
    public int MaxPeers { get; set; } = 64;
    public int MaxPeersPerToken { get; set; } = 1;
    public int SignalingTimeoutSeconds { get; set; } = 10;
    public int ConnectTimeoutSeconds { get; set; } = 30;

    public static WebRtcOptions FromEnvironment()
    {
        var options = new WebRtcOptions();
        var enabledRaw = Environment.GetEnvironmentVariable("GM_WEBRTC_ENABLED");
        var enabled = false;

        if (!string.IsNullOrWhiteSpace(enabledRaw))
        {
            if (!bool.TryParse(enabledRaw.Trim(), out enabled))
            {
                Logging.Warning($"[GameMaster] Ignoring invalid GM_WEBRTC_ENABLED value '{enabledRaw}'.");
                enabled = false;
            }
        }

        options.EnabledRequested = enabled;

        options.NativePath = NullIfBlank(Environment.GetEnvironmentVariable("GM_WEBRTC_NATIVE_PATH"));
        options.IceServers = ParseIceServers(Environment.GetEnvironmentVariable("GM_WEBRTC_ICE_SERVERS"));
        (options.AllowedOrigins, options.AllowAnyOrigin) = ParseOrigins(
            Environment.GetEnvironmentVariable("GM_WEBRTC_ALLOWED_ORIGINS")
        );
        options.MaxPeers = ParseClamped("GM_WEBRTC_MAX_PEERS", 64, 1, 4096);
        options.MaxPeersPerToken = ParseClamped("GM_WEBRTC_MAX_PEERS_PER_TOKEN", 1, 1, 8);
        options.SignalingTimeoutSeconds = ParseClamped("GM_WEBRTC_SIGNALING_TIMEOUT_SECONDS", 10, 1, 60);
        options.ConnectTimeoutSeconds = ParseClamped("GM_WEBRTC_CONNECT_TIMEOUT_SECONDS", 30, 5, 300);

        if (!enabled)
            return options;

        var portRaw = Environment.GetEnvironmentVariable("GM_WEBRTC_PORT");

        if (!string.IsNullOrWhiteSpace(portRaw))
        {
            if (!ushort.TryParse(portRaw.Trim(), out var port) || port == 0)
            {
                options.DisabledReason = "GM_WEBRTC_PORT must be a UDP port from 1 to 65535";

                return options;
            }

            options.Port = port;
        }

        if (!options.AllowAnyOrigin && options.AllowedOrigins.Count == 0)
        {
            options.Enabled = false;
            options.DisabledReason =
                "GM_WEBRTC_ENABLED is set but GM_WEBRTC_ALLOWED_ORIGINS is empty; set it to the browser origin(s), for example https://play.example.com";
            Logging.Error($"[GameMaster] Refusing to start with WebRTC enabled but misconfigured: {options.DisabledReason}.");

            return options;
        }

        options.Enabled = true;

        return options;
    }

    public bool IsOriginAllowed(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin) || !TryNormalizeOrigin(origin, out var normalized))
            return false;

        return AllowAnyOrigin || AllowedOrigins.Contains(normalized);
    }

    internal PeerConnectionOptions ToPeerConnectionOptions()
        => new() { IceServers = IceServers, EnableIceUdpMux = true, PortRangeBegin = Port, PortRangeEnd = Port };

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int ParseClamped(string name, int fallback, int min, int max)
    {
        var raw = Environment.GetEnvironmentVariable(name);

        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        if (!int.TryParse(raw.Trim(), out var value))
        {
            Logging.Warning($"[GameMaster] Ignoring invalid {name} value '{raw}'; using {fallback}.");

            return fallback;
        }

        var clamped = Math.Clamp(value, min, max);
        if (clamped != value)
            Logging.Warning($"[GameMaster] Clamping {name}={value} to {clamped} (allowed {min}..{max}).");

        return clamped;
    }

    private static string[] ParseIceServers(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();
        var servers = new List<string>();
        var dropped = 0;

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("stun:", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("turn:", StringComparison.OrdinalIgnoreCase)
                || part.StartsWith("turns:", StringComparison.OrdinalIgnoreCase))
                servers.Add(part);
            else
                dropped++;
        }

        if (dropped > 0)
            Logging
                .Warning(
                    $"[GameMaster] Ignoring {dropped} GM_WEBRTC_ICE_SERVERS entry(ies) that are not stun:/turn:/turns: URIs."
                );

        return servers.ToArray();
    }

    private static (IReadOnlySet<string> Origins, bool AllowAny) ParseOrigins(string? raw)
    {
        var origins = new HashSet<string>(StringComparer.Ordinal);
        var allowAny = false;

        if (string.IsNullOrWhiteSpace(raw))
            return (origins, allowAny);

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part == "*")
            {
                allowAny = true;
            }
            else if (TryNormalizeOrigin(part, out var normalized))
            {
                origins.Add(normalized);
            }
            else
            {
                Logging.Warning($"[GameMaster] Ignoring invalid GM_WEBRTC_ALLOWED_ORIGINS entry '{part}'.");
            }
        }

        return (origins, allowAny);
    }

    private static bool TryNormalizeOrigin(string raw, out string normalized)
    {
        normalized = "";

        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme is not ("http" or "https"))
            return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return false;
        if (uri.AbsolutePath is not ("" or "/"))
            return false;
        if (string.IsNullOrEmpty(uri.Host))
            return false;
        normalized = $"{uri.Scheme}://{uri.Host}:{uri.Port}";

        return true;
    }
}
