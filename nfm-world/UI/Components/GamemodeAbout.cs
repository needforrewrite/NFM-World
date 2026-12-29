using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Hud;
using NFMWorldLibrary;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI.Components;

/// <summary>
/// What a player should know before picking a gamemode: what it is about, who gets which car and the stage it
/// is tied to.
/// </summary>
public static class GamemodeAbout
{
    private sealed record Line(string Label, string Text);

    /// <summary>The name of the gamemode's own stage, or null when the players choose one.</summary>
    public static string? ArenaName(string gamemode)
        => GamemodeCatalog.Info(gamemode)?.Arena is { } arena
            ? MenuPreferences.GetStageName(VFS, $"data/stages/{arena}.txt") ?? arena
            : null;

    /// <param name="gamemode">Read reactively; the node follows it.</param>
    public static Node Build(Func<string> gamemode)
        => Sx.View(
            name: () => "Gamemode about",
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 3, width: 100.Percent()),
            children:
            [
                Sx.For(
                    each: () => Lines(gamemode()),
                    row: (line, _) => Sx.Text(
                        style: () => Sx.WrappingText(
                            fontSize: 12,
                            foregroundColor: line.Label.Length == 0 ? Theme.TextPrimary : Theme.MenuTextBlue
                        ),
                        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                        text: () => line.Label.Length == 0 ? line.Text : $"{line.Label}: {line.Text}"
                    )
                )
            ]
        );

    private static IReadOnlyList<Line> Lines(string gamemode)
    {
        var summary = GamemodeCatalog.Summary(gamemode);
        var lines = new List<Line>();
        if (summary.Description.Length > 0)
            lines.Add(new Line("", summary.Description));
        foreach (var role in summary.CarRoles)
            lines.Add(new Line(role.Name, Describe(role)));
        if (ArenaName(gamemode) is { } arena)
            lines.Add(new Line("Stage", arena));

        return lines;
    }

    private static string Describe(GamemodeCarRole role)
    {
        var cars = GamemodeCars.Describe(role.Cars);

        if (role.Description.Length == 0)
            return cars;

        return cars.Length > 0 ? $"{cars}. {role.Description}." : $"{role.Description}.";
    }
}
