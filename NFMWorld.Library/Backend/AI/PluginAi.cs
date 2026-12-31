using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Navigation;

namespace NFMWorldLibrary.Backend.AI;

/// <summary>
/// Base class for an AI loaded from a compiled plugin assembly
/// (<c>data/ais/<id>/ai.dll</c>).
/// </summary>
/// <remarks>
/// Mirrors <c>PluginGamemode</c>: the assembly is discovered by folder and loaded
/// into the same collectible context, so a bot is only resident while its race is.
/// Instance state belongs on the instance - two bots on one track must not share a
/// target node.
/// </remarks>
[PluginVisible]
[method: PluginVisible]
public abstract class PluginAi(ClientSidePlayer player, string aiId, BaseClientGamemode gamemode) : BaseAi
{
    [PluginVisible] public string AiId { get; } = aiId;

    /// <summary>The settings the roster gave this bot.</summary>
    [PluginVisible]
    public Dictionary<string, string> Parameters { get; internal set; } = [];

    /// <summary>The player this bot drives.</summary>
    [PluginVisible]
    public ClientSidePlayer Player { get; } = player;

    /// <summary>The car this bot drives, or null before the gamemode creates it.</summary>
    [PluginVisible]
    public BackendCar? Car => Player.Car;

    [PluginVisible] public IReadOnlyList<ClientSidePlayer> Players => gamemode.Players;

    [PluginVisible] public BackendStage CurrentStage => gamemode.CurrentStage;

    /// <summary>The gamemode this bot was attached to.</summary>
    [PluginVisible]
    public string GamemodeId => gamemode.GamemodeId;

    /// <summary>What the gamemode wants this bot to do. It can change during the race.</summary>
    [PluginVisible]
    public BotObjective Objective => gamemode.BotObjectiveFor(Player);

    /// <summary>Whether the gamemode allows this bot to go after that player.</summary>
    [PluginVisible]
    public bool MayAttack(ClientSidePlayer target) => gamemode.BotMayAttack(Player, target);

    /// <summary>Whether the gamemode allows that player to go after this bot.</summary>
    [PluginVisible]
    public bool IsHuntedBy(ClientSidePlayer other) => gamemode.BotMayAttack(other, Player);

    [PluginVisible]
    public NavigationDriver CreateNavigationDriver() => new(CurrentStage, Player);

    /// <summary>Whether a car can stand at that place: not in water, nor inside a wall.</summary>
    [PluginVisible]
    public bool HasGroundAt(fix64 x, fix64 z)
        => CurrentStage.Navigation.TryGetSupportNear(x, z, Car?.Position.Y ?? 0, out _);

    /// <summary>Whether a car would drown at that place. A wall is not water.</summary>
    [PluginVisible]
    public bool IsWaterAt(fix64 x, fix64 z) => CurrentStage.Navigation.IsWaterAt(x, z);

    /// <summary>Called by the host during countdown to warm searches/profiles. Returns true when warm.</summary>
    [PluginVisible]
    public virtual bool WarmUp() => true;

    /// <summary>The gamemode's options, for a bot that changes its driving by the rules.</summary>
    [PluginVisible]
    public Dictionary<string, object>? GamemodeConfig => gamemode.GamemodeConfig;
}
