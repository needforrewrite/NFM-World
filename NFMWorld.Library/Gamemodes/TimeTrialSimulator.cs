using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes.RaceHost;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>
/// Headless time-trial replay validation. Runs the <c>nfmm/timetrial</c> gamemode
/// through the single-player path (client gamemode + in-process
/// <see cref="LocalRaceHost"/>) while feeding the recorded inputs from a
/// <see cref="SavedTimeTrial"/> into the player car each tick.
/// </summary>
public static class TimeTrialSimulator
{
    public static int? Run(string stageName, SavedTimeTrial replay, string carName, int tickLimit)
        => Run(stageName, replay, carName, tickLimit, replay.StageData);

    /// <summary>
    /// Simulates against supplied content rather than the copies the replay carries. The archive
    /// uses this so a replay cannot choose the course or the car it is verified on: both are the
    /// exact archived assets named by their hashes.
    /// </summary>
    public static int? Run(
        string stageName,
        SavedTimeTrial replay,
        string carName,
        int tickLimit,
        StageLoader? stageData,
        Rad3d? carData = null
    )
    {
        // A supplied car is registered under a name no stock or user id can be, so the local
        // install cannot shadow the archived bytes by carrying the same name.
        var playerCarName = carName;
        var registeredCar = false;

        if (carData is not null)
        {
            playerCarName = "__archived_car__";
            BackendGameSparker.dynamic_models[playerCarName] = (0, carData);
            registeredCar = true;
        }

        try
        {
            return RunCore(stageName, replay, playerCarName, tickLimit, stageData);
        }
        finally
        {
            if (registeredCar)
                BackendGameSparker.dynamic_models.Remove(playerCarName);
        }
    }

    private static int? RunCore(string stageName, SavedTimeTrial replay, string carName, int tickLimit, StageLoader? stageData)
    {
        var parameters = new ClientGamemodeParameters
        {
            Players =
            [
                new ClientSidePlayerInfo
                {
                    PlayerName = "Player",
                    CarName = carName,
                    Color = new Color3(255, 0, 0),
                    IsBot = false,
                    IsClientPlayer = true
                }
            ]
        };

        var factory = GamemodeFactory.Create(
            "nfmm/timetrial",
            new Dictionary<string, object>
            {
                ["simulation"] = true
            }
        );

        // Give the host the recorded stage too, not just the client: it builds its own
        // stage from the current files otherwise, so a stage edited since the recording
        // would make valid replays fail (or invalid ones pass).
        var host = LocalRaceHost.Create(stageName, factory, parameters, stageData);

        var context = new BackendGamemodeContext
        {
            CurrentStage = stageData is not null
                ? new BackendStage(stageName, stageData)
                : new BackendStage(stageName),
            RaceState = RaceState.InProgress,
            ServerEventSink = host.SendServerEvent
        };

        var client = factory.CreateGameMode(parameters, context);
        var players = (client as BaseClientGamemode)?.Players;

        var finished = false;
        host.GameFinished += _ => finished = true;

        client.Begin();
        client.Reset();
        host.Start();

        if (replay.RunSeed is { } seed && players is [.., { Car: { } seededCar }])
            seededCar.CarPhysics.VaryStats(seed);

        var tick = 0;

        while (tick <= tickLimit && !finished)
        {
            host.Update();

            if (finished)
                break;

            if (players is [.., { Car: { } car }])
                car.Control.Decode(replay.GetTick(tick) ?? default);

            client.GameTick();
            tick++;
        }

        // The factory owns what it loaded; this one is per run. The host releases its own
        // server gamemode and must go before the factory unloads the plugin behind it.
        client.End();
        host.Dispose();
        factory.End();

        return finished ? tick : null;
    }
}
