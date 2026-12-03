namespace NFMWorld.Gameplay;

public abstract class StageSelectionPhase : BaseStageRenderingPhase
{
    private readonly AroundStageCamera _previewCamera = new();

    public override void Enter()
    {
        base.Enter();
        LoadStageMusic();
    }

    protected override (string Path, double Tempo, double Frequency)? GetMusicTrack()
        => ("data/music/nfm1/stageselectremastered.opus", 1, 1);

    protected override void OnStageLoaded()
    {
        CurrentStage!.FadeFromOverride = 9999999;
        _previewCamera.Reset();
        _previewCamera.AroundStage(Camera, CurrentStage.Backend);
    }

    public override void GameTick()
    {
        base.GameTick();
        if (CurrentStage is not null)
            _previewCamera.AroundStage(Camera, CurrentStage.Backend);
    }

    protected static string CollectionOf(string stageId)
    {
        var slash = stageId.IndexOf('/');

        return slash < 0 ? "stages" : stageId[..slash];
    }
}
