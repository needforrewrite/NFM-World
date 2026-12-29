using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Gameplay;

/// <summary>
/// Plays a saved time trial back from its recorded frames.
/// </summary>
/// <remarks>
/// Frames are playback snapshots, not checkpoints physics can resume from, so nothing here runs
/// the gamemode, drives physics, saves a record or submits anything. The stage and car come from
/// the recording when it carries them, so a changed install cannot silently substitute another.
/// </remarks>
public sealed class ReplayViewerPhase : ReplayPlaybackPhase
{
    private readonly SavedTimeTrial _replay;
    private readonly BackendCar? _car;

    protected override BackendCar? WatchedCar => _car;

    protected override string PresenceMode => "Watching a time trial replay";

    public ReplayViewerPhase(SavedTimeTrial replay, Action? onBack = null) : base(onBack)
    {
        _replay = replay;
        TotalFrames = replay.DemoData.Ticks.Count;
        State.Outdated.Value = SavedTimeTrial.IsOutdated(replay.Version ?? 0);

        StageName = replay.StageName;

        try
        {
            var rad = replay.CarData ?? BackendGameSparker.GetCar(replay.CarName).Rad;

            if (rad is null)
            {
                SetMissing("This recording needs a car that is not installed.");

                return;
            }

            _car = new BackendCar(NFMWorldLibrary.Util.CarSkins.Dress(rad, replay.Cosmetics), 0, 0, 0, true);
            if (replay.Cosmetics is { } cosmetics)
                _car.Cosmetics = cosmetics;
        }
        catch (Exception ex)
        {
            SetMissing($"This recording's car could not be loaded: {ex.Message}");

            return;
        }

        CarsInRace.Add(_car);

        try
        {
            if (replay.StageData is { } stageData)
            {
                BeginStageLoad(replay.StageName, stageData: stageData);
            }
            else if (VFS.FileExists($"data/stages/{replay.StageName}.txt")
                     || VFS.FileExists($"data/stages/{replay.StageName}.radpack"))
            {
                LoadStage(replay.StageName);
            }
            else
            {
                SetMissing($"This recording needs the stage '{replay.StageName}', which is not installed.");

                return;
            }
        }
        catch (Exception ex)
        {
            CurrentStage?.Dispose();
            CurrentStage = null!;
            SetMissing($"This recording's stage could not be loaded: {ex.Message}");

            return;
        }

        if (TotalFrames == 0)
            SetMissing("This recording has no frames.");
    }

#if !NFMW_PREVIEW
    /// <summary>A recording names its soundtrack without carrying it, so a packaged stage's comes from its package.</summary>
    protected override async Task<byte[]?> GetPackagedMusicAsync(string path)
    {
        if (await base.GetPackagedMusicAsync(path) is { } embedded)
            return embedded;

        var stage = _replay.StageName;
        var archived = RadpackReader.IsArchiveId(stage);

        if (!archived && !VFS.FileExists($"data/stages/{stage}.radpack"))
            return null;

        using var loading = LoadingWork.Begin(archived ? "Downloading music..." : "Loading music...");
        var prepared = archived
            ? await ContentCache.PrepareAsync(
                GarageController.ContentClient,
                stage,
                AssetKind.Stage,
                CancellationToken.None
            )
            : ContentPrepareResult.Success;
        var error = prepared.Error;
        var package = prepared.Ok ? await Task.Run(() => RadpackReader.TryReadTrack(stage, out error)) : null;

        await LoadingWork.NextFrame;

        if (package is null)
            Logging.Warning($"Could not get the soundtrack of '{stage}': {error}");

        return package?.EmbeddedMusic?.GetValueOrDefault(path);
    }
#endif

    protected override void ShowFrame(int frame, bool seek)
    {
        if (_car is not null)
            _replay.DemoData.GetEntry(frame).ApplyToCar(_car);
    }
}
