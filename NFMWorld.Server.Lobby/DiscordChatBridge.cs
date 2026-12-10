using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NFMWorldLibrary.Util;
using Remora.Discord.API.Abstractions.Gateway.Commands;
using Remora.Discord.API.Abstractions.Gateway.Events;
using Remora.Discord.Gateway;
using Remora.Discord.Gateway.Extensions;
using Remora.Discord.Gateway.Responders;
using Remora.Results;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Bridges Discord chat and the lobby room: lobby lines go out through a webhook, and messages in
/// one configured Discord channel come in through a Remora.Discord gateway bot.
/// </summary>
public sealed record DiscordChatBridgeConfig(string? WebhookUrl, string? BotToken, ulong? ChannelId)
{
    public bool OutboundEnabled => !string.IsNullOrWhiteSpace(WebhookUrl);
    public bool InboundEnabled => !string.IsNullOrWhiteSpace(BotToken) && ChannelId is { } and not 0;
    public bool AnyEnabled => OutboundEnabled || InboundEnabled;

    public static DiscordChatBridgeConfig FromEnvironment()
    {
        ulong? channelId = ulong.TryParse(Environment.GetEnvironmentVariable("DISCORD_CHANNEL_ID"), out var parsed)
            ? parsed
            : null;

        return new DiscordChatBridgeConfig(
            Environment.GetEnvironmentVariable("DISCORD_WEBHOOK_URL"),
            Environment.GetEnvironmentVariable("DISCORD_BOT_TOKEN"),
            channelId
        );
    }
}

/// <summary>
/// The bridge itself. Disabled directions stay inert: with no webhook configured nothing is
/// posted, and with no bot token/channel the gateway never connects.
/// </summary>
public sealed class DiscordChatBridge(ChatManager chat, DiscordChatBridgeConfig config, HttpClient? http = null)
    : IDisposable
{
    private const int WebhookContentLimit = 2000;

    /// <summary>
    /// The only gateway intents the bot requests: guild message events, plus the privileged
    /// Message Content intent without which message text arrives empty.
    /// </summary>
    internal static GatewayIntents RequiredIntents => GatewayIntents.GuildMessages | GatewayIntents.MessageContent;

    /// <summary>Discord's brand colour, so bridged lines are recognisable in the game transcript.</summary>
    private static readonly Color3 DiscordColor = new(0x58, 0x65, 0xF2);

    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    private readonly bool _ownsHttp = http is null;
    private readonly CancellationTokenSource _shutdown = new();
    private ServiceProvider? _services;

    public bool OutboundEnabled => config.OutboundEnabled;
    public bool InboundEnabled => config.InboundEnabled;

    /// <summary>Creates a bridge from the environment, or null when neither direction is configured.</summary>
    public static DiscordChatBridge? FromEnvironment(ChatManager chat)
    {
        var config = DiscordChatBridgeConfig.FromEnvironment();

        return config.AnyEnabled ? new DiscordChatBridge(chat, config) : null;
    }

    public void Start()
    {
        if (OutboundEnabled)
            Logging.Info("[DiscordBridge] Game-to-Discord webhook relay enabled.");

        if (!InboundEnabled)
            return;

        Logging.Info("[DiscordBridge] Connecting the Discord gateway bot for the configured channel.");

        _services = new ServiceCollection()
            .AddLogging(builder => builder.AddProvider(new LobbyLogProvider()))
            .AddSingleton(this)
            .AddDiscordGateway(_ => config.BotToken!)
            .Configure<DiscordGatewayClientOptions>(
                // Minimal intents: guild message events, plus the privileged content intent. Assigned
                // rather than OR-ed so Remora's default Guilds subscription is not requested.
                options => options.Intents = RequiredIntents
            )
            .AddResponder<DiscordChatResponder>()
            .BuildServiceProvider();

        var gateway = _services.GetRequiredService<DiscordGatewayClient>();
        _ = Task.Run(
            async () =>
            {
                try
                {
                    var result = await gateway.RunAsync(_shutdown.Token);

                    if (!result.IsSuccess && !_shutdown.IsCancellationRequested)
                        Logging.Warning($"[DiscordBridge] Gateway stopped: {result.Error?.Message}");
                }
                catch (Exception ex)
                {
                    Logging.Warning($"[DiscordBridge] Gateway failed: {ex.Message}");
                }
            },
            CancellationToken.None
        );
    }

    /// <summary>Fire-and-forget relay for the chat path; a Discord outage never delays the lobby.</summary>
    public void RelayRoomChat(string sender, string message)
    {
        if (!OutboundEnabled)
            return;

        _ = RelayRoomChatAsync(sender, message);
    }

    public async Task RelayRoomChatAsync(string sender, string message)
    {
        if (!OutboundEnabled || _shutdown.IsCancellationRequested)
            return;

        var payload = new
        {
            username = WebhookUsername(sender),
            content = Truncate(message, WebhookContentLimit),
            // Player names and text are user input; never let them ping the channel.
            allowed_mentions = new { parse = Array.Empty<string>() }
        };

        try
        {
            using var response = await _http.PostAsJsonAsync(config.WebhookUrl, payload, _shutdown.Token);

            if (!response.IsSuccessStatusCode)
                Logging.Warning(
                    $"[DiscordBridge] Webhook refused a lobby line with status {(int)response.StatusCode}."
                );
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Logging.Warning($"[DiscordBridge] Could not post a lobby line to Discord: {ex.Message}");
        }
    }

    /// <summary>
    /// Receives one Discord message mapped to primitives by the responder. Returns whether it was
    /// broadcast into the lobby room. Webhook and bot authors are refused, which is also what stops
    /// this bridge echoing its own outbound lines back into the game.
    /// </summary>
    public bool ReceiveDiscordMessage(
        ulong channelId,
        ulong authorId,
        string? username,
        bool isBot,
        bool isWebhook,
        string? content
    )
    {
        if (!InboundEnabled || channelId != config.ChannelId || authorId == 0 || isBot || isWebhook)
            return false;

        var message = RaceChat.Normalize(content);

        if (message.Length == 0)
            return false;

        chat.BroadcastFromDiscord(SenderGuid(authorId), SenderName(username), message, DiscordColor);

        return true;
    }

    /// <summary>A stable, non-empty id per Discord user, so their lines are not styled as system lines.</summary>
    internal static Guid SenderGuid(ulong discordUserId)
        => new(MD5.HashData(Encoding.UTF8.GetBytes($"discord:{discordUserId}")));

    internal static string SenderName(string? username)
    {
        var name = string.IsNullOrWhiteSpace(username) ? "unknown" : username.Trim();

        return "[Discord] " + Truncate(name, 72);
    }

    /// <summary>Discord rejects webhook usernames containing "discord"; mask it rather than lose the line.</summary>
    internal static string WebhookUsername(string sender)
    {
        var name = sender.Replace("discord", "d***", StringComparison.OrdinalIgnoreCase);

        if (name.Length == 0)
            name = "NFM World";

        return Truncate(name, 80);
    }

    internal static string Truncate(string value, int limit)
    {
        if (value.Length <= limit)
            return value;

        var text = value[..limit];

        return char.IsHighSurrogate(text[^1]) ? text[..^1] : text;
    }

    public void Stop()
    {
        _shutdown.Cancel();
        _services?.Dispose();
        _services = null;

        if (_ownsHttp)
            _http.Dispose();
    }

    public void Dispose()
    {
        Stop();
        _shutdown.Dispose();
    }
}

/// <summary>Maps a gateway message onto the bridge's primitive inputs.</summary>
public sealed class DiscordChatResponder(DiscordChatBridge bridge) : IResponder<IMessageCreate>
{
    public Task<Result> RespondAsync(IMessageCreate gatewayEvent, CancellationToken ct = default)
    {
        var isBot = gatewayEvent.Author.IsBot.TryGet(out var bot) && bot;
        var isWebhook = gatewayEvent.WebhookID.TryGet(out _);

        bridge.ReceiveDiscordMessage(
            gatewayEvent.ChannelID.Value,
            gatewayEvent.Author.ID.Value,
            gatewayEvent.Author.Username,
            isBot,
            isWebhook,
            gatewayEvent.Content
        );

        return Task.FromResult(Result.FromSuccess());
    }
}

/// <summary>Forwards Remora's Microsoft.Extensions.Logging output to the lobby's own log.</summary>
internal sealed class LobbyLogProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new LobbyLogger(categoryName);

    public void Dispose()
    {
    }

    private sealed class LobbyLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel)
            => !category.StartsWith("System.Net.Http", StringComparison.Ordinal)
               && logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (!IsEnabled(logLevel))
                return;

            var shortCategory = category[(category.LastIndexOf('.') + 1)..];
            var line = $"[Discord:{shortCategory}] {formatter(state, exception)}";

            if (exception is not null)
                line += $" ({exception.GetType().Name}: {exception.Message})";

            switch (logLevel)
            {
                case LogLevel.Warning:
                    Logging.Warning(line);

                    break;
                case LogLevel.Error or LogLevel.Critical:
                    Logging.Error(line);

                    break;
                default:
                    Logging.Info(line);

                    break;
            }
        }
    }
}
