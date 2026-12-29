using NFMWorld.Gameplay.RaceHost;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend.Gamemodes;
using NFMWorldLibrary.Files;

namespace NFMWorld.Gameplay;

public partial class RacePhase
{
    /// <summary>How long recording goes on after the finish.</summary>
    private const int ReplayTailTicks = (int)(5 * Physics.TargetTps);

    private RaceReplayRecorder? _replay;
    private int _replayTail;

    private void StartReplayRecording()
    {
        if (_host is NetworkRaceHost && SettingsMenu.RecordOnlineRaces && GamemodeInstance is BaseClientGamemode gamemode)
            _replay = new RaceReplayRecorder(CurrentStage!.Backend, StageName!, gamemode.GamemodeId);
    }

    private void RecordReplayTick()
    {
        if (_replay is not { } replay
            || RaceState is not (RaceState.InProgress or RaceState.Finished)
            || GamemodeInstance is not BaseClientGamemode gamemode)
            return;

        foreach (var player in gamemode.Players)
        {
            if (player.Car is not { } car)
                continue;

            if (HasRemotePrediction(car))
            {
                var visual = CurrentStage!.GetCarVisual(car);
                replay.Record(player, visual.Position, visual.Rotation);
            }
            else
                replay.Record(player, car.Position, car.Rotation);
        }

        replay.EndTick();
        if (replay.IsFull || (RaceState == RaceState.Finished && ++_replayTail >= ReplayTailTicks))
            SaveReplay();
    }

    private void SaveReplay()
    {
        if (_replay?.Finish() is { } recorded)
            _ = RaceReplayStore.Save(recorded);
        _replay = null;
    }
}
