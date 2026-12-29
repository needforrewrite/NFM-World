using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>What a gamemode wants one of its bots to do right now.</summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public enum BotObjective
{
    /// <summary>The AI decides from the gamemode's id and options.</summary>
    Default,

    /// <summary>Drive the course and leave the others alone.</summary>
    Race,

    /// <summary>Hunt whoever <c>BotMayAttack</c> allows and ignore the course.</summary>
    Attack,

    /// <summary>Drive the course and stunt off every jump, whatever the power meter says.</summary>
    Stunt,

    /// <summary>
    /// Stay away from whoever <c>BotMayAttack</c> lets hunt this bot and keep the power up. Rams at speed when the
    /// bot may attack somebody itself.
    /// </summary>
    Flee
}
