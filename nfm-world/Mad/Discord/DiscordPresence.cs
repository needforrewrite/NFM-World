using System.Buffers;
using System.Text;
using System.Text.Json;

namespace NFMWorld.Discord;

public sealed record DiscordPresenceButton(string Label, string Url);

/// <summary>The game the player is in; everybody in it has to report the same <paramref name="Id"/>.</summary>
public sealed record DiscordParty(string Id, int Size, int Max);

/// <summary>Something a Discord user did: accepted our invite, or asked to join.</summary>
public abstract record DiscordEvent
{
    public sealed record Join(string Secret) : DiscordEvent;

    public sealed record JoinRequest(string UserId, string UserName) : DiscordEvent;
}

/// <summary>
/// One Discord Rich Presence activity. <see cref="ActivityKey"/> groups updates that belong to the
/// same activity so the elapsed timer is kept while its details change (laps, player counts).
/// </summary>
public sealed record DiscordPresence(
    string Details,
    string? State = null,
    string? LargeImage = null,
    string? LargeImageText = null,
    string? SmallImage = null,
    string? SmallImageText = null,
    DiscordPresenceButton? Button1 = null,
    DiscordPresenceButton? Button2 = null,
    long? StartTimestamp = null,
    string? ActivityKey = null,
    DiscordParty? Party = null,
    string? JoinSecret = null
)
{
    public DiscordPresence Normalize()
    {
        var details = Clean(Details, 128, 2) ?? "NFM World";
        var state = Clean(State, 128, 2);
        var largeImage = CleanImage(LargeImage);
        var largeImageText = Clean(LargeImageText, 128, 1);
        var smallImage = CleanImage(SmallImage);
        var smallImageText = Clean(SmallImageText, 128, 1);

        return this with
        {
            Details = details,
            State = state,
            LargeImage = largeImage,
            LargeImageText = largeImageText,
            SmallImage = smallImage,
            SmallImageText = smallImageText,
            // Discord refuses an activity that has both buttons and a join secret.
            Button1 = JoinSecret is null ? CleanButton(Button1) : null,
            Button2 = JoinSecret is null ? CleanButton(Button2) : null,
            StartTimestamp = StartTimestamp is > 0 ? StartTimestamp : null
        };
    }

    private static string? Clean(string? value, int max, int min)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var builder = new StringBuilder(Math.Min(value.Length, max));

        foreach (var character in value.Trim())
        {
            if (char.IsControl(character))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                    builder.Append(' ');

                continue;
            }

            builder.Append(character);

            if (builder.Length >= max)
                break;
        }

        var cleaned = builder.ToString().Trim();

        return cleaned.Length >= min ? cleaned : null;
    }

    private static string? CleanImage(string? value)
    {
        var url = Clean(value, 512, 2);

        return url is not null
               && Uri.TryCreate(url, UriKind.Absolute, out var uri)
               && uri.Scheme is "http" or "https"
            ? url
            : null;
    }

    private static DiscordPresenceButton? CleanButton(DiscordPresenceButton? button)
    {
        if (button is null)
            return null;

        var label = Clean(button.Label, 32, 1);
        var url = Clean(button.Url, 512, 2);

        return label is not null
               && url is not null
               && Uri.TryCreate(url, UriKind.Absolute, out var uri)
               && uri.Scheme is "http" or "https"
            ? new DiscordPresenceButton(label, url)
            : null;
    }
}

public static class DiscordIpcProtocol
{
    public const int HandshakeOpcode = 0;
    public const int FrameOpcode = 1;
    public const int CloseOpcode = 2;
    public const int PingOpcode = 3;
    public const int PongOpcode = 4;

    private const int MaxPayloadBytes = 1024 * 1024;

    public static byte[] EncodeFrame(int opcode, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[8 + payload.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0, 4), opcode);
        BitConverter.TryWriteBytes(frame.AsSpan(4, 4), payload.Length);
        payload.CopyTo(frame.AsSpan(8));

        return frame;
    }

    public static byte[] EncodeHandshake(string clientId)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", 1);
            writer.WriteString("client_id", clientId);
            writer.WriteEndObject();
        }

        return EncodeFrame(HandshakeOpcode, buffer.WrittenSpan);
    }

    public static byte[] EncodeSetActivity(int pid, DiscordPresence presence, string nonce)
    {
        var normalized = presence.Normalize();
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("cmd", "SET_ACTIVITY");
            writer.WriteStartObject("args");
            writer.WriteNumber("pid", pid);
            writer.WriteStartObject("activity");
            writer.WriteString("details", normalized.Details);

            if (normalized.State is { } state)
                writer.WriteString("state", state);

            if (normalized.StartTimestamp is { } start)
            {
                writer.WriteStartObject("timestamps");
                writer.WriteNumber("start", start);
                writer.WriteEndObject();
            }

            if (normalized.LargeImage is not null
                || normalized.LargeImageText is not null
                || normalized.SmallImage is not null
                || normalized.SmallImageText is not null)
            {
                writer.WriteStartObject("assets");

                if (normalized.LargeImage is { } large)
                    writer.WriteString("large_image", large);

                if (normalized.LargeImageText is { } largeText)
                    writer.WriteString("large_text", largeText);

                if (normalized.SmallImage is { } small)
                    writer.WriteString("small_image", small);

                if (normalized.SmallImageText is { } smallText)
                    writer.WriteString("small_text", smallText);

                writer.WriteEndObject();
            }

            if (normalized.Party is { } party)
            {
                writer.WriteStartObject("party");
                writer.WriteString("id", party.Id);
                writer.WriteStartArray("size");
                writer.WriteNumberValue(party.Size);
                writer.WriteNumberValue(party.Max);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            if (normalized.JoinSecret is { } secret)
            {
                writer.WriteStartObject("secrets");
                writer.WriteString("join", secret);
                writer.WriteEndObject();
            }

            if (normalized.Button1 is not null || normalized.Button2 is not null)
            {
                writer.WriteStartArray("buttons");

                foreach (var button in new[] { normalized.Button1, normalized.Button2 })
                {
                    if (button is null)
                        continue;

                    writer.WriteStartObject();
                    writer.WriteString("label", button.Label);
                    writer.WriteString("url", button.Url);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteBoolean("instance", false);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return EncodeFrame(FrameOpcode, buffer.WrittenSpan);
    }

    public static byte[] EncodeSubscribe(string evt, string nonce)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("cmd", "SUBSCRIBE");
            writer.WriteString("evt", evt);
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return EncodeFrame(FrameOpcode, buffer.WrittenSpan);
    }

    /// <summary>Accepts a request to join: Discord then hands that user our join secret.</summary>
    public static byte[] EncodeAcceptJoinRequest(string userId, string nonce)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("cmd", "SEND_ACTIVITY_JOIN_INVITE");
            writer.WriteStartObject("args");
            writer.WriteString("user_id", userId);
            writer.WriteEndObject();
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return EncodeFrame(FrameOpcode, buffer.WrittenSpan);
    }

    public static DiscordEvent? DecodeEvent(JsonElement message)
    {
        if (!message.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        // A successful SUBSCRIBE is answered with the event's name too, but without its data.
        switch (Text(message, "evt"))
        {
            case "ACTIVITY_JOIN" when Text(data, "secret") is { } secret:

                return new DiscordEvent.Join(secret);
            case "ACTIVITY_JOIN_REQUEST" when data.TryGetProperty("user", out var user)
                                              && user.ValueKind == JsonValueKind.Object
                                              && Text(user, "id") is { } id:

                return new DiscordEvent.JoinRequest(id, Text(user, "global_name") ?? Text(user, "username") ?? "Someone");
            default:

                return null;
        }

        static string? Text(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    public static byte[] EncodeClearActivity(int pid, string nonce)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("cmd", "SET_ACTIVITY");
            writer.WriteStartObject("args");
            writer.WriteNumber("pid", pid);
            writer.WriteEndObject();
            writer.WriteString("nonce", nonce);
            writer.WriteEndObject();
        }

        return EncodeFrame(FrameOpcode, buffer.WrittenSpan);
    }

    public static async Task<(int Opcode, byte[] Payload)?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[8];

        if (!await ReadExactlyAsync(stream, header, ct))
            return null;

        var opcode = BitConverter.ToInt32(header, 0);
        var length = BitConverter.ToInt32(header, 4);

        if (length < 0 || length > MaxPayloadBytes)
            return null;

        var payload = new byte[length];

        if (length > 0 && !await ReadExactlyAsync(stream, payload, ct))
            return null;

        return (opcode, payload);
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var read = 0;

        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[read..], ct);

            if (count <= 0)
                return false;

            read += count;
        }

        return true;
    }
}
