using NFMWorld.PluginSystem;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Backend.Gamemodes;

[PluginVisible]
[method: PluginVisible]
public partial class PhysicsController(IReadOnlyList<ClientSidePlayer> players, BackendStage stage)
{
    private int _newTick = 0;

    [PluginVisible] public bool CarCollisionsEnabled { get; set; } = true;

    [PluginVisible]
    public void GameTick()
    {
        for (var i = 0; i < players.Count; i++)
        {
            var player = players[i];

            if (player.Car is not { HasLeftRace: true } && player.Bot is { } bot)
            {
                using var aiProfile = FrameProfile.Measure(FrameProfilePhase.Ai);
                bot.RunAi();
            }
        }

        using var physicsProfile = FrameProfile.Measure(FrameProfilePhase.Physics);

        // Inter-car collision at original tickrate (21.4 TPS)

        if (CarCollisionsEnabled && ++_newTick == Physics.OriginalTicksPerNewTick)
        {
            for (int i = 0; i < players.Count; i++)

            for (int j = 0; j < players.Count; j++)
            {
                if (i != j && players[i].Car is { } leftCar && players[j].Car is { } rightCar)
                {
                    leftCar.Collide(rightCar, stage);
                }
            }

            _newTick = 0;
        }

        foreach (var player in players)
        {
            player.Car?.Drive(stage);
        }
    }
}
