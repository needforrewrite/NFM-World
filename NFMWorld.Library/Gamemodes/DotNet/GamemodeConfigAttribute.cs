using System.Diagnostics.CodeAnalysis;
using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Gamemodes.DotNet;

// These three are only ever reached through reflection, from an assembly loaded at run time, so a
// trimmed build has no static evidence that anything uses them. Without the annotation the trimmer
// removes their constructors and properties and the plugin fails with "Method not found".

[AttributeUsage(AttributeTargets.Assembly)]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public class GamemodeAttribute : Attribute
{
    public required string Name { get; set; }
    public required string Description { get; set; }

    /// <summary>
    /// People needed to start a race, not counting bots. Above one, the gamemode is not offered in singleplayer.
    /// </summary>
    public int MinPlayers { get; set; } = 1;

    /// <summary>
    /// Divides the players into 2 to 4 teams; 0 for none. Players pick theirs in the lobby, and each player's
    /// <c>Team</c> is then 1 up to this. See <see cref="GamemodeTeams"/> for names and colours.
    /// </summary>
    public int Teams { get; set; }

    /// <summary>
    /// The shipped stage this gamemode is always played on, or null when the players choose one.
    /// </summary>
    public string? Arena { get; set; }

    /// <summary>
    /// The gamemode gives every player a car, so nobody chooses one before the race.
    /// </summary>
    public bool PicksCars { get; set; }
}

/// <summary>
/// Which cars one group of players gets, shown in the menus before the race. Handing them out is up to
/// the server gamemode, through <see cref="GamemodeCars"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public class GamemodeCarRoleAttribute(string name) : Attribute
{
    /// <summary>Who this is about, such as "Zombies".</summary>
    public string Name { get; } = name;

    /// <summary>A <see cref="GamemodeCars"/> pool.</summary>
    public string Cars { get; set; } = GamemodeCars.Any;

    /// <summary>What sets the role apart, such as "10x health".</summary>
    public string Description { get; set; } = "";
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public class GamemodeConfigPropertyAttribute : Attribute
{
    public required string Name { get; set; }
    public required Type Type { get; set; }
    public required string Label { get; set; }
    public required string Description { get; set; }
    public string? VisibleWhenProperty { get; set; }
    public string? VisibleWhenValue { get; set; }
    public bool InvertVisibility { get; set; }
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
[PluginVisible(Visible.IncludingAllMembersOfType)]
public class GamemodeConfigPropertyOptionAttribute(string property) : Attribute
{
    public string Property { get; } = property;
    public required string Label { get; set; }
    public required string Value { get; set; }
}
