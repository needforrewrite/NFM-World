using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary;

namespace NFMWorld.Audio;

internal static class MusicLoader
{
    internal static (string Path, double Tempo, double Frequency)? GetStageTrack(ClientStage? stage)
    {
        if (stage is null || string.IsNullOrEmpty(stage.MusicPath))

            return null;

        var remastered = GameSparker.UseRemasteredMusic && !string.IsNullOrEmpty(stage.RemasteredMusicPath);

        return ($"data/music/{(remastered ? stage.RemasteredMusicPath : stage.MusicPath)}",
            remastered ? 1d : stage.MusicTempoMul,
            remastered ? 1d : stage.MusicFreqMul);
    }

    internal static async Task<IRadicalMusic> LoadAsync(string path, double tempo, byte[]? embedded = null)
    {
        using var loading = LoadingWork.Begin("Loading music...");

        if (!OperatingSystem.IsBrowser())

            return await Task.Run<IRadicalMusic>(() => FaudioMusic.Load(path, tempo, embedded));

        await LoadingWork.NextFrame;
        using var stream = embedded is not null ? new MemoryStream(embedded, writable: false) : TheVFS.VFS.OpenRead(path);

        return await WebAudioMusic.LoadAsync(stream, Path.GetExtension(path), tempo);
    }
}
