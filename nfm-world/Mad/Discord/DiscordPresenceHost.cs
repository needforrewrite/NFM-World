using System.Text.Json;
using NFMWorld.Gameplay;
using NFMWorldLibrary;

namespace NFMWorld.Discord;

/// <summary>Hands the current phase's presence to Discord, with one timer per activity.</summary>
public sealed class DiscordPresenceHost : IDisposable
{
    private const long UpdateIntervalMs = 250;

    private readonly DiscordPresenceService _service = new(ResolveClientIdAsync, DiscordIpcTransport.ConnectAsync);
    private long _nextUpdate;
    private string? _activityKey;
    private long _startedAt;

    public DiscordPresenceHost() => _service.Start();

    /// <summary>Called every frame, on the game thread.</summary>
    public void Update(BasePhase phase, bool enabled)
    {
        _service.SetEnabled(enabled);
        var now = System.Environment.TickCount64;

        if (!enabled || now < _nextUpdate)
            return;

        _nextUpdate = now + UpdateIntervalMs;
        var presence = phase.Presence;

        if (presence?.ActivityKey != _activityKey)
        {
            _activityKey = presence?.ActivityKey;
            _startedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        _service.SetPresence(presence is null ? null : presence with { StartTimestamp = _startedAt });
    }

    /// <summary>The archive's own Discord application, so no id has to be baked into the build.</summary>
    private static async Task<string?> ResolveClientIdAsync(CancellationToken ct)
    {
        var configured = System.Environment.GetEnvironmentVariable("NFMW_DISCORD_CLIENT_ID");

        if (DiscordPresenceService.IsValidClientId(configured))
            return configured;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var document = JsonDocument.Parse(
            await http.GetStringAsync($"{ArchiveEndpoint.Url.TrimEnd('/')}/auth/discord/client-id", ct)
        );
        var id = document.RootElement.GetProperty("clientId").GetString();

        return DiscordPresenceService.IsValidClientId(id) ? id : null;
    }

    public void Dispose() => _service.Dispose();
}
