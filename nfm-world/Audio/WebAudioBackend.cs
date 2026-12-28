// Web Audio output for the game's decoded PCM.
//
// FAudio has no wasm build, so the browser plays through AudioBufferSourceNodes instead of source
// voices; everything above this - the decoders, the tempo logic, the callers - is unchanged. The
// same file compiles for the desktop head (this project is shared), where every call is a no-op and
// the FAudio classes are used, so the browser-only pieces sit behind WEB_AUDIO.

using System.Diagnostics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary;
#if WEB_AUDIO
using Maxine.Extensions.Collections;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
#endif

namespace NFMWorld.Audio;

#if !WEB_AUDIO
/// <summary>
/// Stand-in for the browser's audio backend on a desktop build, where <c>WebAudioSoundClip</c> and
/// <c>WebAudioMusic</c> are never constructed. Exists so the browser classes do not need their own
/// conditional compilation.
/// </summary>
public static partial class WebAudioBackend
{
    public static bool IsAvailable => false;

    internal static int CreateBuffer(ReadOnlySpan<byte> pcm16, int sampleRate, int channels) => 0;

    internal static Task<int> DecodeAudioAsync(byte[] encoded) => Task.FromResult(0);
    internal static Task<float> MeasureMusicGainAsync(int buffer) => Task.FromResult(1f);
    internal static double GetBufferDuration(int buffer) => 0;
    internal static double GetSourcePlaybackPosition(int source) => 0;
    internal static int StartBuffer(int buffer, double volume, double rate, bool loop) => 0;
    internal static int StartBufferAt(
        int buffer,
        double volume,
        double rate,
        bool loop,
        double offset,
        double loopStart,
        double loopEnd
    ) => 0;

    internal static void StopSource(int source)
    {
    }

    internal static void SetSourceVolume(int source, double volume)
    {
    }

    internal static void SetSourceRate(int source, double rate)
    {
    }

    internal static void SetSourcePosition(int source, double x, double y, double z)
    {
    }

    internal static void SetListener(
        double x,
        double y,
        double z,
        double fx,
        double fy,
        double fz,
        double ux,
        double uy,
        double uz
    )
    {
    }

    internal static bool IsSourceActive(int source) => false;

    internal static void SetSourcePaused(int source, bool paused)
    {
    }

    internal static void ReleaseBuffer(int buffer)
    {
    }

    internal static void StopAll()
    {
    }

    public static void SetAllVolumes(float volume)
    {
    }

    public static void StopAllSounds() => WebAudioSoundClip.StopAll();
}
#else
/// <summary>
/// <see cref="ISoundClip"/> and <see cref="IRadicalMusic"/> over the page's Web Audio API.
///
/// The decoded buffers are handed to JavaScript once per clip/track as a byte copy, so the game's
/// pooled arrays can be returned as soon as the AudioBuffer exists.
/// </summary>
[SupportedOSPlatform("browser")]
public static partial class WebAudioBackend
{
    private const string Module = "audio.js";

    /// <summary>Whether the page has an AudioContext. False when construction is blocked (no user
    /// gesture yet), in which case every call is a no-op - the game plays silently, as it does on a
    /// machine without an audio device.</summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                return AudioAvailable();
            }
            catch
            {
                return false;
            }
        }
    }

    [JSImport("audioAvailable", Module)]
    private static partial bool AudioAvailable();

    /// <summary>Copies PCM into an AudioBuffer and returns its handle, or 0 on failure.</summary>
    internal static int CreateBuffer(ReadOnlySpan<byte> pcm16, int sampleRate, int channels)
    {
        if (pcm16.IsEmpty)
            return 0;

        return CreateBufferNative(pcm16.ToArray(), sampleRate, channels);
    }

    [JSImport("createBuffer", Module)]
    private static partial int CreateBufferNative(byte[] pcm16, int sampleRate, int channels);

    /// <summary>Hands a compressed track to the page's decoder, which is the only way the wasm
    /// build can read Ogg Vorbis or Opus - libsndfile has no wasm build. Returns a buffer handle,
    /// or 0 when the page cannot decode it.</summary>
    internal static Task<int> DecodeAudioAsync(byte[] encoded) => DecodeAudioNative(encoded);

    [JSImport("decodeAudio", Module)]
    private static partial Task<int> DecodeAudioNative(byte[] encoded);

    [JSImport("decodedSampleRate", Module)]
    private static partial int DecodedSampleRate(int buffer);

    [JSImport("decodedChannels", Module)]
    private static partial int DecodedChannels(int buffer);

    [JSImport("decodedPcm16", Module)]
    private static partial byte[] DecodedPcm16(int buffer);

    [JSImport("decodedFloatFrames", Module)]
    private static partial byte[] DecodedFloatFrames(int buffer, int startFrame, int frameCount);

    internal static async Task<float> MeasureMusicGainAsync(int buffer)
    {
        var sampleRate = DecodedSampleRate(buffer);
        var channels = DecodedChannels(buffer);

        if (sampleRate <= 0 || channels <= 0)
            return 1f;

        const int framesPerChunk = 16384;
        var loudness = new MusicLoudness(sampleRate, channels);
        var timer = Stopwatch.StartNew();

        for (var startFrame = 0;; startFrame += framesPerChunk)
        {
            var pcm = DecodedFloatFrames(buffer, startFrame, framesPerChunk);
            loudness.AddFloatPcm(pcm);

            if (pcm.Length < framesPerChunk * channels * sizeof(float))
                break;

            if (timer.ElapsedMilliseconds >= 4)
            {
                await LoadingWork.NextFrame;
                timer.Restart();
            }
        }

        return loudness.GetGain();
    }

    internal static async Task<DecodeResult> DecodeTrackForUploadAsync(byte[] encoded)
    {
        var buffer = await DecodeAudioNative(encoded);

        if (buffer == 0)
            throw new InvalidDataException("The browser could not decode the soundtrack.");

        try
        {
            var channels = DecodedChannels(buffer);
            var pcm = DecodedPcm16(buffer);

            if (pcm.Length == 0 || channels is < 1 or > 2)
                throw new InvalidDataException("The soundtrack must have one or two audio channels.");
            var samples = SafeArrayPool<byte>.Shared.Rent(pcm.Length);
            pcm.CopyTo(samples.AsSpan(0, pcm.Length));

            return new DecodeResult(samples, DecodedSampleRate(buffer), (AudioChannels)channels, true);
        }
        finally
        {
            ReleaseBuffer(buffer);
        }
    }

    [JSImport("startBuffer", Module)]
    internal static partial int StartBuffer(int buffer, double volume, double rate, bool loop);

    [JSImport("bufferDuration", Module)]
    internal static partial double GetBufferDuration(int buffer);

    [JSImport("sourcePlaybackPosition", Module)]
    internal static partial double GetSourcePlaybackPosition(int source);

    /// <summary>Starts <paramref name="buffer"/> after <paramref name="offset"/> seconds, so a
    /// looping track can be started at the point it should already be at.</summary>
    [JSImport("startBufferAt", Module)]
    internal static partial int StartBufferAt(
        int buffer,
        double volume,
        double rate,
        bool loop,
        double offset,
        double loopStart,
        double loopEnd
    );

    [JSImport("stopSource", Module)]
    internal static partial void StopSource(int source);

    [JSImport("setSourceVolume", Module)]
    internal static partial void SetSourceVolume(int source, double volume);

    [JSImport("setSourceRate", Module)]
    internal static partial void SetSourceRate(int source, double rate);

    [JSImport("setSourcePosition", Module)]
    internal static partial void SetSourcePosition(int source, double x, double y, double z);

    [JSImport("setListener", Module)]
    internal static partial void SetListener(
        double x,
        double y,
        double z,
        double fx,
        double fy,
        double fz,
        double ux,
        double uy,
        double uz
    );

    [JSImport("isSourceActive", Module)]
    internal static partial bool IsSourceActive(int source);

    [JSImport("setSourcePaused", Module)]
    internal static partial void SetSourcePaused(int source, bool paused);

    [JSImport("releaseBuffer", Module)]
    internal static partial void ReleaseBuffer(int buffer);

    [JSImport("stopAll", Module)]
    private static partial void StopAll();

    /// <summary>Applies a volume to every sound effect currently playing.</summary>
    public static void SetAllVolumes(float volume)
    {
        foreach (var clip in WebAudioSoundClip.Active)
            clip.ApplyVolume(volume);
    }

    /// <summary>Stops every sound effect currently playing.</summary>
    public static void StopAllSounds() => WebAudioSoundClip.StopAll();
}
#endif

/// <summary>A short sound effect played through Web Audio. Replaces <c>FaudioSoundClip</c>.</summary>
public sealed class WebAudioSoundClip : ISoundClip
{
    private sealed class Sample(int buffer, int monoBuffer)
    {
        public int Buffer { get; } = buffer;
        public int MonoBuffer { get; } = monoBuffer;
        public int Users { get; set; } = 1;

        public void Release()
        {
            if (--Users != 0)
                return;
            WebAudioBackend.ReleaseBuffer(Buffer);
            if (MonoBuffer != Buffer)
                WebAudioBackend.ReleaseBuffer(MonoBuffer);
        }
    }

    /// <summary>Clips started and not yet stopped, for the bulk volume/stop operations.</summary>
    internal static readonly List<WebAudioSoundClip> Active = [];

    private static bool _paused;

    private readonly Sample _sample;
    private int Buffer => _spatial ? _sample.MonoBuffer : _sample.Buffer;
    public bool IsActive => _source != 0;
    private int _source;
    private readonly bool _spatial;
    private readonly bool _followPosition;
    private bool _loop;
    private bool _disposed;
    private Vector3 _position;
    private Vector3 _playPosition;

    public WebAudioSoundClip(string filePath)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        using var stream = NFMWorldLibrary.TheVFS.VFS.OpenRead(filePath);
        using var decoded = AudioDecoder.Decode(stream, extension);

        var buffer = WebAudioBackend.CreateBuffer(
            decoded.PcmData.AsSpan(0, decoded.PcmData.Count),
            decoded.SampleRate,
            (int)decoded.Channels
        );
        var monoBuffer = (int)decoded.Channels == 1
            ? buffer
            : WebAudioBackend.CreateBuffer(
                SpatialAudio.ToMono(decoded.PcmData.AsSpan(0, decoded.PcmData.Count), (int)decoded.Channels),
                decoded.SampleRate,
                1
            );
        _sample = new Sample(buffer, monoBuffer);
    }

    private WebAudioSoundClip(WebAudioSoundClip sample, bool followPosition)
    {
        _sample = sample._sample;
        _sample.Users++;
        _spatial = true;
        _followPosition = followPosition;
    }

    public ISoundClip CreateSpatialInstance(bool followPosition = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return new WebAudioSoundClip(this, followPosition);
    }

    public void SetPosition(Vector3 position)
    {
        if (!SpatialAudio.Finite(position))
            return;
        _position = position;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        _sample.Release();
    }

    private void ApplySpatial()
    {
        if (_source == 0 || !_spatial)
            return;
        var position = _loop || _followPosition ? _position : _playPosition;
        WebAudioBackend.SetSourcePosition(_source, position.X, position.Y, position.Z);
        ApplyVolume(SoundEffects.Volume);
    }

    public static void UpdateSpatialSounds()
    {
        for (var i = Active.Count - 1; i >= 0; i--)
        {
            var clip = Active[i];

            if (!WebAudioBackend.IsSourceActive(clip._source))
            {
                clip._source = 0;
                Active.RemoveAt(i);
            }
            else if (clip._spatial)
                clip.ApplySpatial();
        }
    }

    public void Play() => Start(loop: false);

    public void Loop() => Start(loop: true);

    public static void SetAllPaused(bool paused)
    {
        _paused = paused;
        foreach (var clip in Active)
            WebAudioBackend.SetSourcePaused(clip._source, paused);
    }

    public static void StopAll()
    {
        foreach (var clip in Active.ToArray())
            clip.Stop();
        _paused = false;
    }

    public void Stop()
    {
        Active.Remove(this);

        if (_source == 0)
            return;
        WebAudioBackend.StopSource(_source);
        _source = 0;
    }

    internal void ApplyVolume(double volume)
    {
        if (_source != 0)
            WebAudioBackend.SetSourceVolume(
                _source,
                volume * (_spatial ? SpatialAudio.Gain(_loop || _followPosition ? _position : _playPosition) : 1)
            );
    }

    private void Start(bool loop)
    {
        if (_disposed)
            return;
        Stop();

        if (Buffer == 0)
            return;
        _loop = loop;
        _playPosition = _position;

        if (_spatial && !loop && SpatialAudio.Gain(_playPosition) <= 0)
            return;

        var source = WebAudioBackend.StartBuffer(Buffer, _spatial ? 0 : SoundEffects.Volume, 1.0, loop);

        if (source != 0)
        {
            _source = source;
            ApplySpatial();
            if (_paused)
                WebAudioBackend.SetSourcePaused(source, true);
            if (!Active.Contains(this))
                Active.Add(this);
        }
    }
}

/// <summary>A music track played through Web Audio. Replaces <c>FaudioMusic</c>.</summary>
public sealed class WebAudioMusic : ISeekableMusic
{
    private readonly int _buffer;
    private readonly float _normalizationGain = 1f;
    private readonly double _trackLoopStart;
    private double _loopStart;

    /// <summary>Zero plays to the end of the track before looping.</summary>
    private double _loopEnd;

    private int _source;
    private float _volume = IRadicalMusic.CurrentVolume;
    private double _rate = 1.0;
    private double _offsetSeconds;
    private bool _paused;
    private bool _disposed;

    /// <summary>An unplayable instance, for a track that could not be loaded - every call is a
    /// no-op, matching <c>FaudioMusic</c>'s failure state.</summary>
    public WebAudioMusic() => _disposed = true;

    /// <summary>Ogg Vorbis and Opus have no managed decoder on the browser, so those are decoded by
    /// the page and arrive as a ready AudioBuffer handle.</summary>
    public static async Task<WebAudioMusic> LoadAsync(Stream stream, string extension, double tempomul)
    {
        if (AudioDecoder.IsTrackContainer(extension))
        {
            using var track = AudioDecoder.OpenContainedTrack(stream, out var innerExtension);

            return await LoadAsync(track, innerExtension, tempomul);
        }

        if (extension.TrimStart('.').ToLowerInvariant() is not ("opus" or "ogg" or "oga"))
            return await LoadPcmAsync(stream, extension, tempomul);

        using var encoded = new MemoryStream();
        stream.CopyTo(encoded);
        var buffer = await WebAudioBackend.DecodeAudioAsync(encoded.ToArray());

        if (buffer == 0)
            return new WebAudioMusic();

        try
        {
            var gain = await WebAudioBackend.MeasureMusicGainAsync(buffer);

            return new WebAudioMusic(buffer, tempomul, gain);
        }
        catch
        {
            WebAudioBackend.ReleaseBuffer(buffer);

            throw;
        }
    }

    private static async Task<WebAudioMusic> LoadPcmAsync(Stream stream, string extension, double tempomul)
    {
        using var decoded = AudioDecoder.DecodeTrack(stream, extension);
        var channels = (int)decoded.Channels;
        var loudness = new MusicLoudness(decoded.SampleRate, channels);
        int chunkBytes = 16384 * channels * sizeof(short);
        var timer = Stopwatch.StartNew();

        for (var offset = 0; offset < decoded.PcmData.Count; offset += chunkBytes)
        {
            var count = Math.Min(chunkBytes, decoded.PcmData.Count - offset);
            loudness.AddPcm16(decoded.PcmData.AsSpan(offset, count));

            if (offset + count < decoded.PcmData.Count && timer.ElapsedMilliseconds >= 4)
            {
                await LoadingWork.NextFrame;
                timer.Restart();
            }
        }

        var buffer = WebAudioBackend.CreateBuffer(decoded.PcmData.AsSpan(0, decoded.PcmData.Count), decoded.SampleRate, channels);

        return new WebAudioMusic(buffer, tempomul, loudness.GetGain(), (double)decoded.LoopStartFrame / decoded.SampleRate);
    }

    private WebAudioMusic(int buffer, double tempomul, float normalizationGain, double loopStartSeconds = 0)
    {
        _buffer = buffer;
        _normalizationGain = normalizationGain;
        _loopStart = _trackLoopStart = loopStartSeconds;
        _rate = tempomul;
        DurationSeconds = WebAudioBackend.GetBufferDuration(buffer);
    }

    public double DurationSeconds { get; }
    public double SourceDurationSeconds => DurationSeconds;
    public double PositionSeconds => _source == 0 ? _offsetSeconds : WebAudioBackend.GetSourcePlaybackPosition(_source);

    public void Play()
    {
        if (_disposed || _buffer == 0)
            return;

        StopSource();
        _offsetSeconds = 0;
        _paused = false;
        StartSource();
    }

    public void SetPaused(bool paused)
    {
        if (_disposed || _buffer == 0 || _paused == paused)
            return;

        _paused = paused;

        if (paused)
        {
            _offsetSeconds = PositionSeconds;
            StopSource();
        }
        else
        {
            StartSource();
        }
    }

    public void Seek(double seconds)
    {
        if (_disposed || DurationSeconds <= 0 || !double.IsFinite(seconds))
            return;

        _offsetSeconds = Math.Clamp(seconds, 0, Math.BitDecrement(DurationSeconds));
        StopSource();
        if (!_paused)
            StartSource();
    }

    public void SetLoop(MusicLoop? loop)
    {
        if (_disposed || _buffer == 0)
            return;

        var position = PositionSeconds;
        var end = Math.Min(loop?.End ?? 0, DurationSeconds);
        var start = loop?.Start ?? 0;
        (_loopStart, _loopEnd) = start < end ? (start, end) : (_trackLoopStart, 0);

        if (_loopEnd > 0 && position >= _loopEnd)
            position = _loopStart;

        if (_source == 0 && !_paused)
            return;

        _offsetSeconds = position;

        if (_source != 0)
        {
            StopSource();
            StartSource();
        }
    }

    public void SetVolume(float vol)
    {
        _volume = vol;
        if (_source != 0)
            WebAudioBackend.SetSourceVolume(_source, _volume * _normalizationGain);
    }

    public float GetVolume() => _volume;

    public void SetFreqMultiplier(double multiplier)
    {
        _rate = multiplier;
        if (_source != 0)
            WebAudioBackend.SetSourceRate(_source, multiplier);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopSource();
        if (_buffer != 0)
            WebAudioBackend.ReleaseBuffer(_buffer);
    }

    private void StartSource()
        => _source = WebAudioBackend.StartBufferAt(
            _buffer,
            _volume * _normalizationGain,
            _rate,
            loop: true,
            offset: _offsetSeconds,
            loopStart: _loopStart,
            loopEnd: _loopEnd
        );

    private void StopSource()
    {
        if (_source == 0)
            return;
        WebAudioBackend.StopSource(_source);
        _source = 0;
    }
}
