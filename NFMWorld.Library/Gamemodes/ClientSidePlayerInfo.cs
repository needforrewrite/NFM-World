using System.Diagnostics.CodeAnalysis;
using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>Which AI drives a bot: a shipped id or <c>archive/&lt;sha256&gt;</c>, and its settings.</summary>
public sealed record AiSpec(string Id, Dictionary<string, string> Parameters);

/// <summary>
/// The information for <see cref="ClientSidePlayer"/> in the client gamemode.
/// </summary>
[PluginVisible]
public partial class ClientSidePlayerInfo
{
    [PluginVisible] public required string PlayerName { get; init; } = "Player";
    [PluginVisible] public required string CarName { get; init; } = "nfmm/radicalone";
    [PluginVisible] public required Color3 Color { get; init; } = new Color3(255, 0, 0);
    [PluginVisible] public Color3?[]? CarColors { get; init; }
    [PluginVisible] public NFMWorldLibrary.Util.WheelAppearance? Wheels { get; init; }
    [PluginVisible] public NFMWorldLibrary.Util.CarCosmetics? Cosmetics { get; init; }

    /// <summary>
    /// If true, player is controlled by AI.
    /// </summary>
    [PluginVisible]
    public required bool IsBot { get; init; } = false;

    /// <summary>
    /// Whether the player is the client player, i.e. the player that hosts the client gamemode.
    /// </summary>
    [PluginVisible]
    public required bool IsClientPlayer { get; init; } = false;

    /// <summary>
    /// This player's id in the match, which is what a relayed car state is addressed by.
    /// </summary>
    [PluginVisible]
    public Guid Id { get; init; }

    /// <summary>
    /// The player whose client simulates this one, for a bot. Bots have no connection of their
    /// own, so the client that owns them simulates them and relays their state.
    /// </summary>
    [PluginVisible]
    public Guid OwnerId { get; init; }

    /// <summary>Overrides the AI the gamemode would attach to this bot.</summary>
    public AiSpec? Ai { get; init; }

    /// <summary>1 up to the gamemode's <c>Teams</c>, or 0 in a gamemode without teams.</summary>
    [PluginVisible]
    public int Team { get; set; }

    /// <summary>The colour a team or role painted this car in, or null for the owner's own paint.</summary>
    [PluginVisible]
    public Color3? Livery { get; private init; }

    /// <summary>The same player in another car, or in a livery that covers their own paint.</summary>
    internal ClientSidePlayerInfo Dressed(string car, Color3? livery)
    {
        var own = string.Equals(car, CarName, StringComparison.OrdinalIgnoreCase);
        var cosmetics = Cosmetics;

        if (livery is { } color)
            cosmetics = CarLivery.Cosmetics(cosmetics, color);

        // A skin belongs to one model.
        if (!own && cosmetics?.Skin is not null)
        {
            cosmetics = Util.CarCosmetics.Normalize(cosmetics);
            cosmetics.Skin = null;
        }

        return new ClientSidePlayerInfo
        {
            PlayerName = PlayerName,
            CarName = car,
            Color = livery ?? Color,
            CarColors = livery is { } paint ? CarLivery.Paint(paint) : CarColors,
            Wheels = own && livery is null ? Wheels : null,
            Cosmetics = cosmetics,
            Livery = livery,
            IsBot = IsBot,
            IsClientPlayer = IsClientPlayer,
            Id = Id,
            OwnerId = OwnerId,
            Ai = Ai,
            Team = Team,
            AccountId = AccountId,
            Muted = Muted
        };
    }

    public int AccountId { get; init; }

    public bool Muted { get; init; }

    public ClientSidePlayerInfo()
    {
    }

    [SetsRequiredMembers]
    [PluginVisible]
    public ClientSidePlayerInfo(string playerName, string carName, Color3 color, bool isBot, bool isClientPlayer)
    {
        PlayerName = playerName;
        CarName = carName;
        Color = color;
        IsBot = isBot;
        IsClientPlayer = isClientPlayer;
    }
}
