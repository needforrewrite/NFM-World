using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using Microsoft.Extensions.Caching.Memory;
using NFMWorld.Archive.Data;
using NFMWorldLibrary;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive;

public sealed record StageDetails(string ContentHash, ushort Laps, bool Aerial, StagePhysics Physics, bool HasSoundtrack);

public sealed class StageSoundtracks(FileStorage storage, ArchiveOptions options, ILogger<StageSoundtracks> logger)
    : IDisposable
{
    private const int MaxTrackBytes = RadpackLimits.MaxCompressedBytes;
    private const int PreviewSampleRate = 44100;
    private static readonly string MusicRoot = Path.Combine(AppContext.BaseDirectory, "data", "music");
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });
    private readonly SemaphoreSlim _work = new(2);

    public async Task<StageDetails?> GetDetailsAsync(Asset asset, CancellationToken ct)
    {
        var key = (asset.ContentHash, "stage-details");

        if (_cache.TryGetValue(key, out StageDetails? details))
            return details;

        await _work.WaitAsync(ct);

        try
        {
            if (_cache.TryGetValue(key, out details))
                return details;

            var stage = await ReadStageAsync(asset, ct);
            details = stage is null ? null : new StageDetails(
                asset.ContentHash,
                stage.nlaps,
                stage.Aerial,
                stage.Physics,
                HasTrack(stage, stage.musicPath)
            );
            _cache.Set(key, details, new MemoryCacheEntryOptions().SetSize(256).SetSlidingExpiration(TimeSpan.FromMinutes(15)));

            return details;
        }
        finally
        {
            _work.Release();
        }
    }

    public async Task<byte[]?> PreviewAsync(Asset asset, CancellationToken ct)
    {
        var key = (asset.ContentHash, "preview");

        if (_cache.TryGetValue(key, out byte[]? cached) && cached is not null)
            return cached;

        await _work.WaitAsync(ct);

        try
        {
            if (_cache.TryGetValue(key, out cached) && cached is not null)
                return cached;

            var stage = await ReadStageAsync(asset, ct);

            if (stage is null || !HasTrack(stage, stage.musicPath))
                return null;

            await using var source = OpenTrack(stage, stage.musicPath);

            if (source is null)
                return null;

            var filters = PlaybackFilters(stage.musicTempoMul, stage.musicFreqMul);
            var preview = await TranscodeAsync(source, Path.GetExtension(stage.musicPath), filters, ct);
            if (preview is not null)
                _cache.Set(
                    key,
                    preview,
                    new MemoryCacheEntryOptions().SetSize(preview.Length)
                        .SetSlidingExpiration(TimeSpan.FromHours(1))
                );

            return preview;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Win32Exception
                                   || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not preview the soundtrack for stage {AssetId}", asset.Id);

            return null;
        }
        finally
        {
            _work.Release();
        }
    }

    private async Task<StageLoader?> ReadStageAsync(Asset asset, CancellationToken ct)
    {
        try
        {
            await using var file = storage.OpenRead(asset.StoragePath);

            if (file is null || file.Length < 4 || file.Length > RadpackLimits.MaxCompressedBytes + RadpackCipher.Overhead)
                return null;

            var bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes, ct);

            return (RadpackSerializer.Deserialize(bytes) as RadpackStage)?.Stage;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            logger.LogWarning(ex, "Could not read stage {AssetId}", asset.Id);

            return null;
        }
    }

    private static bool HasTrack(StageLoader stage, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || Demuxer(Path.GetExtension(path)) is null)
            return false;

        if (stage.EmbeddedMusic?.TryGetValue(path, out var data) == true)
            return data is { Length: > 0 and <= MaxTrackBytes };

        return ShippedPath(path) is { } shipped && File.Exists(shipped);
    }

    private static Stream? OpenTrack(StageLoader stage, string path)
    {
        if (stage.EmbeddedMusic?.TryGetValue(path, out var data) == true)
            return new MemoryStream(data, writable: false);

        if (ShippedPath(path) is not { } shipped)
            return null;

        var file = File.OpenRead(shipped);

        if (file.Length is > 0 and <= MaxTrackBytes)
            return file;

        file.Dispose();

        return null;
    }

    private static string? ShippedPath(string path)
    {
        var normalized = path.Replace('\\', '/');

        if (normalized.Contains(':')
            || normalized.Any(char.IsControl)
            || normalized.Split('/').Any(part => part is "" or "." or ".."))
            return null;

        var full = Path.GetFullPath(Path.Combine(MusicRoot, normalized));

        return full.StartsWith(MusicRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : null;
    }

    private static string? Demuxer(string? extension) => extension?.ToLowerInvariant() switch
    {
        ".mp3" or ".mpga" => "mp3",
        ".ogg" or ".oga" or ".opus" => "ogg",
        ".wav" or ".wave" => "wav",
        ".flac" => "flac",
        ".aiff" or ".aif" or ".aifc" => "aiff",
        ".zip" or ".zipo" or ".radq" => "zip",
        ".mod" or ".xm" or ".it" or ".s3m" or ".mptm" or ".stm" or ".nst"
            or ".mtm" or ".669" or ".amf" or ".ams" or ".dbm" or ".digi" or ".dmf" or ".dsm" or ".far"
            or ".gdm" or ".ice" or ".imf" or ".j2b" or ".m15" or ".mdl" or ".med" or ".mo3" or ".mt2"
            or ".okt" or ".plm" or ".psm" or ".pt36" or ".ptm" or ".sfx" or ".sfx2" or ".st26"
            or ".ult" or ".wow" or ".symmod" => "libopenmpt",
        _ => null
    };

    private static string PlaybackFilters(double tempo, double frequency)
    {
        List<string> filters = [];

        if (double.IsFinite(tempo) && tempo > 0)
        {
            tempo = Math.Clamp(tempo, 0.01, 100);

            while (tempo < 0.5)
            {
                filters.Add("atempo=0.5");
                tempo *= 2;
            }

            while (tempo > 2)
            {
                filters.Add("atempo=2");
                tempo /= 2;
            }

            if (tempo != 1)
                filters.Add($"atempo={tempo.ToString("R", CultureInfo.InvariantCulture)}");
        }

        if (double.IsFinite(frequency) && frequency > 0)
        {
            var rate = (int)Math.Round(PreviewSampleRate * Math.Clamp(frequency, 0.5, 2));
            if (rate != PreviewSampleRate)
                filters.Add(
                    FormattableString.Invariant($"aresample={PreviewSampleRate},asetrate={rate},aresample={PreviewSampleRate}")
                );
        }

        return string.Join(',', filters);
    }

    private async Task<byte[]?> TranscodeAsync(Stream source, string? extension, string filters, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        return await DecodeAsync(source, Demuxer(extension), filters, timeout.Token);
    }

    private async Task<byte[]?> DecodeAsync(Stream source, string? format, string filters, CancellationToken ct)
    {
        if (format is null)
            return null;

        if (format == "zip")
        {
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.Length > 0);
            var inner = Demuxer(Path.GetExtension(entry?.Name));

            if (entry is null || entry.Length is <= 0 or > MaxTrackBytes || inner is null or "zip")
                return null;

            await using var unpacked = entry.Open();

            return await EncodeMp3Async(unpacked, inner, filters, ct);
        }

        return await EncodeMp3Async(source, format, filters, ct);
    }

    private async Task<byte[]?> EncodeMp3Async(Stream source, string format, string filters, CancellationToken ct)
    {
        var start = new ProcessStartInfo(options.SoundtrackFfmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "PATHEXT", "SystemRoot", "windir", "TEMP", "TMP", "TMPDIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value)
                start.Environment[name] = value;

        // libopenmpt needs a seekable input. FFmpeg's cache makes the bounded pipe seekable.
        string[] arguments = [
            "-loglevel", "quiet", "-nostdin", "-protocol_whitelist", "cache,pipe", "-f", format,
            "-read_ahead_limit", "-1", "-i", "cache:pipe:0", "-map", "0:a:0", "-map_metadata", "-1",
            "-t", "30", "-c:a", "libmp3lame", "-b:a", "128k", "-ac", "2",
            "-ar", PreviewSampleRate.ToString(CultureInfo.InvariantCulture),
            "-fs", "600000", "-f", "mp3"
        ];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        if (filters.Length > 0)
        {
            start.ArgumentList.Add("-af");
            start.ArgumentList.Add(filters);
        }

        start.ArgumentList.Add("pipe:1");

        using var process = Process.Start(start) ?? throw new IOException("Could not start FFmpeg.");
        using var cancel = ct.Register(() =>
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }
            }
        );
        using var output = new MemoryStream();
        await Task.WhenAll(
            FeedAsync(source, process.StandardInput.BaseStream, ct),
            process.StandardOutput.BaseStream.CopyToAsync(output, ct),
            process.WaitForExitAsync(ct)
        );

        return process.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
    }

    private static async Task FeedAsync(Stream source, Stream input, CancellationToken ct)
    {
        await using (input)
        {
            var buffer = new byte[81920];
            int remaining = MaxTrackBytes;

            while (remaining > 0)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), ct);

                if (read == 0)
                    return;

                try
                {
                    await input.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                catch (IOException)
                {
                    return;
                } // FFmpeg may finish the clip before consuming the track.
                remaining -= read;
            }
        }
    }

    public void Dispose()
    {
        _cache.Dispose();
        _work.Dispose();
    }
}
