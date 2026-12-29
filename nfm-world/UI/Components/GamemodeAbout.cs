using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Hud;
using NFMWorldLibrary;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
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
    /// <param name="carRestriction">The game's car restriction, read the same way.</param>
    public static Node Build(Func<string> gamemode, Func<string?>? carRestriction = null)
        => Sx.View(
            name: () => "Gamemode about",
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 3, width: 100.Percent()),
            children:
            [
                Sx.For(
                    each: () => Lines(gamemode(), MultiplayerCarRestriction.Find(carRestriction?.Invoke())),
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

    private static IReadOnlyList<Line> Lines(string gamemode, MultiplayerCarRestriction? restriction)
    {
        var summary = GamemodeCatalog.Summary(gamemode);
        var lines = new List<Line>();
        if (summary.Description.Length > 0)
            lines.Add(new Line("", summary.Description));
        foreach (var role in summary.CarRoles)
            lines.Add(new Line(role.Name, Describe(role, restriction)));
        if (ArenaName(gamemode) is { } arena)
            lines.Add(new Line("Stage", arena));

        return lines;
    }

    private static string Describe(GamemodeCarRole role, MultiplayerCarRestriction? restriction)
    {
        var cars = GamemodeCars.Describe(role.Cars);
        var named = role.Cars.Contains('/');

        if (role.Cars != GamemodeCars.Any && restriction is { Cars: not null })
            cars = named && cars.Length > 0 ? $"{restriction.Label} cars most like {cars}" : $"{restriction.Label} cars";
        else if (named && cars.Length > 0)
            cars += " or a similar published car";

        if (role.Description.Length == 0)
            return cars;

        return cars.Length > 0 ? $"{cars}. {role.Description}." : $"{role.Description}.";
    }
}
