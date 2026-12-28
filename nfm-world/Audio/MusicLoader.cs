using NFMWorldLibrary;

namespace NFMWorld.Audio;

internal static class MusicLoader
{
    internal static (string Path, double Tempo, double Frequency, MusicLoop? Loop)? GetStageTrack(ClientStage? stage)
    {
        if (stage is null || string.IsNullOrEmpty(stage.MusicPath))
            return null;

        var remastered = GameSparker.UseRemasteredMusic && !string.IsNullOrEmpty(stage.RemasteredMusicPath);

        return ($"data/music/{(remastered ? stage.RemasteredMusicPath : stage.MusicPath)}",
            remastered ? 1d : stage.MusicTempoMul,
            remastered ? 1d : stage.MusicFreqMul,
            remastered ? null : stage.MusicLoop);
    }

    internal static async Task<ISeekableMusic> LoadAsync(
        string path,
        double tempo,
        byte[]? embedded = null,
        MusicLoop? loop = null
    )
    {
        using var loading = LoadingWork.Begin("Loading music...");
        ISeekableMusic music;

        if (!OperatingSystem.IsBrowser())
            music = await Task.Run(() => FaudioMusic.Load(path, tempo, embedded));
        else
        {
            await LoadingWork.NextFrame;
            using var stream = embedded is not null ? new MemoryStream(embedded, writable: false) : TheVFS.VFS.OpenRead(path);
            music = await WebAudioMusic.LoadAsync(stream, Path.GetExtension(path), tempo);
        }

        if (loop is not null)
            music.SetLoop(loop);

        return music;
    }
}
