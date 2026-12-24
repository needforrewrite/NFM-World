using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>The teams a gamemode can divide its players into. Team 0 is no team.</summary>
[PluginVisible(Visible.IncludingAllMembersOfType)]
public static class GamemodeTeams
{
    public const int Max = 4;

    public static string Name(int team) => team switch
    {
        1 => "Red",
        2 => "Blue",
        3 => "Green",
        4 => "Yellow",
        _ => ""
    };

    public static Color3 Color(int team) => team switch
    {
        1 => new Color3(235, 64, 52),
        2 => new Color3(56, 128, 255),
        3 => new Color3(64, 200, 96),
        4 => new Color3(255, 205, 50),
        _ => new Color3(255, 255, 255)
    };
}
