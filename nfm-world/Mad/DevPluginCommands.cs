using NFMWorld.Gameplay;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Plugins;
using Logging = NFMWorldLibrary.Logging;

namespace NFMWorld;

/// <summary>
/// Console commands that start a race with a locally built plugin. Each run loads the plugin's file
/// afresh, so rebuilding and repeating the command picks up the change.
/// </summary>
internal static class DevPluginCommands
{
    public static void Register(DevConsole console)
    {
        console.RegisterCommand("gamemode", (_, args) => Gamemode(args));
        console.RegisterCommand("ai", (_, args) => Ai(args));
    }

    private static void Gamemode(string[] args)
    {
        var (positional, settings) = Split(args);

        if (positional.Count == 0)
        {
            Logging.Info("Usage: gamemode <id> [stage] [car] [bots] [key=value ...]");

            return;
        }

        var id = positional[0];
        var config = new Dictionary<string, object>();

        foreach (var property in GamemodeCatalog.ConfigProperties(id))
        {
            if (property.Options.Count > 0)
                config[property.Name] = property.Options[0].Value;
        }

        foreach (var (key, value) in settings)
            config[key] = value;

        var car = positional.ElementAtOrDefault(2) ?? MenuHistory.LastPlayed.Car;
        var players = Roster(car, positional.ElementAtOrDefault(3), fallback: 0, ai: null);
        Start(id, positional.ElementAtOrDefault(1), config, players);
    }

    private static void Ai(string[] args)
    {
        var (positional, settings) = Split(args);

        if (positional.Count == 0)
        {
            Logging.Info("Usage: ai <id> [stage] [bots] [key=value ...]");

            return;
        }

        var id = positional[0];

        if (!TheVFS.VFS.FileExists($"data/ais/{id}/ai.dll"))
        {
            Logging.Warning($"No AI at data/ais/{id}/ai.dll.");

            return;
        }

        var players = Roster(
            MenuHistory.LastPlayed.Car,
            positional.ElementAtOrDefault(2),
            fallback: 3,
            new AiSpec(id, settings)
        );
        var config = new Dictionary<string, object> { ["constraint"] = "both" };
        Start("nfmm/pvp", positional.ElementAtOrDefault(1), config, players);
    }

    private static (List<string> Positional, Dictionary<string, string> Settings) Split(string[] args)
    {
        var positional = new List<string>();
        var settings = new Dictionary<string, string>();

        foreach (var arg in args)
        {
            var equals = arg.IndexOf('=');

            if (equals < 0)
                positional.Add(arg);
            else
                settings[arg[..equals]] = arg[(equals + 1)..];
        }

        return (positional, settings);
    }

    private static ClientSidePlayerInfo[] Roster(string car, string? bots, int fallback, AiSpec? ai)
    {
        var count = int.TryParse(bots, out var parsed) ? Math.Clamp(parsed, 0, FreePlayRoster.MaxOpponents) : fallback;
        var roster = FreePlayRoster.Create(car).Take(1 + count).ToArray();

        for (var i = 1; ai is not null && i < roster.Length; i++)
            roster[i] = FreePlayRoster.Bot(roster[i].CarName, roster[i].PlayerName, ai);

        return roster;
    }

    private static void Start(string gamemodeId, string? stage, Dictionary<string, object> config, ClientSidePlayerInfo[] players)
    {
        stage ??= GamemodeCatalog.Info(gamemodeId)?.Arena ?? MenuHistory.Stage;

        if (!TheVFS.VFS.FileExists($"data/stages/{stage}.txt") && !TheVFS.VFS.FileExists($"data/stages/{stage}.radpack"))
        {
            Logging.Warning($"Stage '{stage}' not found.");

            return;
        }

        try
        {
            // Releases a previous run's plugin before its replacement is loaded.
            GameSparker.PopGroup(PhaseManager.Groups.Event);
            var factory = GamemodeFactory.Create(gamemodeId, config);
            LocalRaceHost? host = null;

            try
            {
                host = LocalRaceHost.CreateDeferred(stage, factory, new ClientGamemodeParameters { Players = players });
                var race = new RacePhase(stage, factory, players, host);
                race.Exited += (_, _) => GameSparker.PopGroup(PhaseManager.Groups.Event);
                GameSparker.PushPhase(race, PhaseManager.Groups.Event);
            }
            catch
            {
                host?.Dispose();
                factory.End();

                throw;
            }
        }
        catch (Exception ex)
        {
            Logging.Error($"Could not start '{gamemodeId}': {ex}");
        }
    }
}
