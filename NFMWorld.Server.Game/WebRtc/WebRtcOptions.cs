using Maxine.DataChannel;

namespace NFMWorldLibrary.Multiplayer;

// Configuration for the browser WebRTC server transport. Offers reach the GM only
// relayed, HMAC-signed by the lobby over its HTTP API (POST /webrtc/offer), so there
// is no public browser signaling endpoint and no CORS/origin configuration here.
// Environment variables (all optional unless noted):
//   GM_WEBRTC_ENABLED=true          required to enable; otherwise WebRTC stays disabled and ENet is unchanged
//   GM_WEBRTC_ICE_SERVERS           comma-separated stun:/turn:/turns: URIs passed to libdatachannel (TURN credentials belong here, never in logs)
//   GM_WEBRTC_PORT                  shared ICE UDP port (default 7004)
//   GM_WEBRTC_NATIVE_PATH           explicit path to libdatachannel 0.25.0 (datachannel.dll / libdatachannel.so); otherwise the native loader default search is used
//   GM_WEBRTC_MAX_PEERS             global cap on simultaneous WebRTC peers, pending and connected (default 64, clamped 1..4096)
//   GM_WEBRTC_MAX_PEERS_PER_TOKEN   simultaneous peers per join token before a pending peer is displaced by a reconnect (default 1, clamped 1..8)
//   GM_WEBRTC_SIGNALING_TIMEOUT_SECONDS  budget for the answer plus ICE gathering (default 10, clamped 1..60)
//   GM_WEBRTC_CONNECT_TIMEOUT_SECONDS    budget from peer allocation until both data channels are open (default 30, clamped 5..300)
public sealed class WebRtcOptions
{
    // Hard cap for one lobby-relayed signaling request body. A browser SDP offer with full ICE candidates is a few KB.
    public const int MaxRequestBytes = 64 * 1024;

    public bool Enabled { get; set; }
    public bool EnabledRequested { get; set; }
    public string? DisabledReason { get; set; }
    public string? NativePath { get; set; }
    public string[] IceServers { get; set; } = Array.Empty<string>();
    public ushort Port { get; set; } = 7004;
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

        options.Enabled = true;

        return options;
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
}
