using System.IO.Compression;
using System.Runtime.InteropServices;
using Maxine.Extensions.Collections;
using NFMWorld.Audio.FAudioBindings;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Sentry;
using NFMWorldLibrary;

namespace NFMWorld.Audio;

/// <summary>
/// Implements <see cref="IRadicalMusic"/> by driving an FAudio source voice directly, with
/// NAudio and LibOpenMPT.NET for decoding.
/// <para>
/// This replaces the FNA <c>SoundEffect</c>/<c>SoundEffectInstance</c>-based implementation:
/// playback, volume, pause and pitch are all FAudio calls now, and decoded PCM is submitted
/// straight to the source voice as an <c>FAudioBuffer</c> with no <c>SoundEffect</c> in between.
/// </para>
/// </summary>
public sealed class FaudioMusic : ISeekableMusic
{
    private readonly DecodeResult _decoded;
    private readonly float _normalizationGain = 1f;
    private readonly uint _trackLoopStartFrame;
    private uint _loopStartFrame;
    private uint _loopEndFrame;
    private float _volume = IRadicalMusic.CurrentVolume;

    /// <summary>
    /// Whether this instance holds decodable audio. Cleared by <see cref="Dispose"/> so that a
    /// second dispose is a no-op - <see cref="_decoded"/>'s pooled buffer is returned to the pool
    /// by <see cref="DecodeResult.Dispose"/>, and returning it twice would corrupt the pool.
    /// </summary>
    private bool _readable;

    /// <summary>
    /// Tempo-stretched PCM, produced at load time when the requested tempo multiplier is not 1.0.
    /// Held separately from <see cref="_decoded"/> because stretching returns a pooled buffer that
    /// this class owns. When empty, <see cref="_decoded"/>'s own PCM is played instead.
    /// </summary>
    private DisposableArraySegment<byte> _stretchedPcm;

    private readonly bool _hasStretchedPcm;

    private IntPtr _voice;
    private uint _startFrame;
    private bool _paused;

    /// <summary>
    /// Pins the PCM array FAudio reads from. The buffer stays queued on the voice for as long as
    /// it plays, so the array must not move or be freed until the voice is destroyed.
    /// </summary>
    private GCHandle _pcmHandle;

    /// <summary>
    /// Playback rate multiplier. Distinct from the constructor's tempo multiplier: that one is
    /// applied by time-stretching the PCM at load (preserving pitch), whereas this one is a
    /// resampling rate applied to the live voice (which shifts pitch with it).
    /// </summary>
    private double _frequencyRatio = 1.0;

    /// <summary>
    /// Creates an empty, unplayable music instance. All methods are no-ops.
    /// </summary>
    public FaudioMusic()
    {
        _readable = false;
    }

    /// <summary>
    /// Loads and decodes a music track from a VFS path.
    /// </summary>
    /// <param name="file">VFS path to the audio file.</param>
    /// <param name="tempomul">Initial tempo multiplier (1.0 = normal speed).</param>
    public FaudioMusic(string file, double tempomul) : this(() => VFS.OpenRead(file), file, tempomul)
    {
    }

    /// <summary>Decodes and disposes an embedded music stream.</summary>
    public FaudioMusic(Stream stream, string file, double tempomul) : this(() => stream, file, tempomul)
    {
    }

    internal static FaudioMusic Load(string file, double tempo, byte[]? embedded)
        => new(
            () => embedded is null ? VFS.OpenRead(file) : new MemoryStream(embedded, writable: false),
            file,
            tempo,
            throwOnError: true
        );

    private FaudioMusic(Func<Stream> open, string file, double tempomul, bool throwOnError = false)
    {
        ZipArchive? archive = null;
        Stream? entryStream = null;

        try
        {
            // The shared decoder handles containers, trackers and stream formats.
            using var stream = open();
            var result = AudioDecoder.DecodeTrack(stream, Path.GetExtension(file));

            _decoded = result;

            // Time-stretch at load rather than resampling on the voice: the requested tempo
            // multiplier is a tempo change, and playing it back fast would transpose the music.

            if (Math.Abs(tempomul - 1.0) > 0.01)
            {
                _stretchedPcm = TempoStretcher.Process(result.PcmData, result.SampleRate, (int)result.Channels, tempomul);
                _hasStretchedPcm = true;
            }

            var loudness = new MusicLoudness(result.SampleRate, (int)result.Channels);
            var pcm = PcmToPlay;
            var playbackFrames = (uint)(pcm.Count / (sizeof(short) * (int)result.Channels));

            if (result.LoopStartFrame > 0 && playbackFrames > 0)
            {
                _loopStartFrame = _trackLoopStartFrame = Math.Min(
                    playbackFrames - 1,
                    (uint)Math.Round((double)result.LoopStartFrame * playbackFrames / result.FrameCount)
                );
            }

            _loopEndFrame = playbackFrames;

            loudness.AddPcm16(pcm.AsSpan(0, pcm.Count));
            _normalizationGain = loudness.GetGain();
            _readable = true;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            Logging.Error($"Failed to load music '{file}': {e}");
            _readable = false;

            // Dispose() short-circuits on !_readable, so a buffer stretched before the failure
            // has to be returned to the pool here or it leaks.

            if (_hasStretchedPcm)
            {
                _stretchedPcm.Dispose();
                _stretchedPcm = default;
            }

            _decoded.Dispose();

            if (throwOnError)
                throw;
        }
        finally
        {
            archive?.Dispose();
            entryStream?.Dispose();
        }
    }

    public void SetPaused(bool p0)
    {
        if (!_readable || _voice == IntPtr.Zero)
            return;

        _paused = p0;
        if (p0)
            FAudio.FAudioSourceVoice_Stop(_voice, 0, 0);
        else
            FAudio.FAudioSourceVoice_Start(_voice, 0, 0);
    }

    public void Dispose()
    {
        if (!_readable)
            return;
        _readable = false;

        var stretched = _hasStretchedPcm ? _stretchedPcm : default;
        var decoded = _decoded;

        // The music fade runs past this call on a thread pool thread that is still reading the
        // pinned PCM, so the pin and both pooled buffers are only released once the voice is gone.
        void ReleasePcm()
        {
            if (_pcmHandle.IsAllocated)
                _pcmHandle.Free();

            if (_hasStretchedPcm)
                stretched.Dispose();

            decoded.Dispose();
        }

        var engine = FaudioEngine.Instance;

        if (_voice != IntPtr.Zero && engine is not null)
        {
            engine.FadeOutAndDestroy(_voice, ReleasePcm);
            _voice = IntPtr.Zero;

            return;
        }

        DestroyVoice();
        ReleasePcm();
    }

    /// <summary>The PCM actually played: the stretched copy when one was produced, else the decoded original.</summary>
    private DisposableArraySegment<byte> PcmToPlay =>
        _hasStretchedPcm ? _stretchedPcm : _decoded.PcmData;

    private uint FrameCount => _readable ? (uint)(PcmToPlay.Count / (sizeof(short) * (int)_decoded.Channels)) : 0;

    public double DurationSeconds => _readable ? (double)FrameCount / _decoded.SampleRate : 0;

    public double SourceDurationSeconds => _readable ? (double)_decoded.FrameCount / _decoded.SampleRate : 0;

    public double PositionSeconds => _readable ? (double)PositionFrame / _decoded.SampleRate : 0;

    private uint PositionFrame
    {
        get
        {
            if (FrameCount == 0 || _voice == IntPtr.Zero)
                return 0;

            FAudio.FAudioSourceVoice_GetState(_voice, out var state, 0);

            var position = _startFrame + state.SamplesPlayed;
            if (position >= _loopEndFrame)
                position = _loopStartFrame + (position - _loopEndFrame) % (_loopEndFrame - _loopStartFrame);

            return (uint)position;
        }
    }

    public void SetLoop(MusicLoop? loop)
    {
        var frames = FrameCount;

        if (frames == 0)
            return;

        var position = PositionFrame;
        _loopStartFrame = _trackLoopStartFrame;
        _loopEndFrame = frames;

        if (loop is { } range)
        {
            var framesPerSecond = frames / SourceDurationSeconds;
            var start = range.Start * framesPerSecond;
            var end = Math.Min(range.End * framesPerSecond, frames);

            if ((uint)Math.Min(start, frames) < (uint)end)
                (_loopStartFrame, _loopEndFrame) = ((uint)start, (uint)end);
        }

        if (_voice != IntPtr.Zero)
            PlayFrom(position < _loopEndFrame ? position : _loopStartFrame);
    }

    public void Play()
    {
        _paused = false;
        _volume = IRadicalMusic.CurrentVolume;
        PlayFrom(0);
    }

    public void Seek(double seconds)
    {
        var frames = FrameCount;

        if (frames == 0 || !double.IsFinite(seconds))
            return;

        var frame = (uint)Math.Clamp(seconds * _decoded.SampleRate, 0, _loopEndFrame - 1);
        PlayFrom(frame);
    }

    private void PlayFrom(uint frame)
    {
        if (!_readable)
            return;

        // A voice is single-use once its buffers are flushed, and the pitch/volume state from a
        // previous run must not leak into this one, so start from a fresh voice each Play -
        // mirroring what the old SoundEffectInstance-per-Play did.
        DestroyVoice();

        var engine = FaudioEngine.Instance;

        if (engine is null)
            return; // no audio device - play silently rather than failing

        _voice = engine.CreateSourceVoice(_decoded.SampleRate, (int)_decoded.Channels);

        if (_voice == IntPtr.Zero)
            return;

        if (!TrySubmitBuffer(frame))
        {
            DestroyVoice();

            return;
        }

        _startFrame = frame;
        ApplyVolume();
        ApplyFreqMultiplier();

        if (!_paused)
            FAudio.FAudioSourceVoice_Start(_voice, 0, 0);
    }

    /// <summary>
    /// Pins the decoded PCM and queues it on the current voice as an infinitely looping buffer.
    /// </summary>
    private bool TrySubmitBuffer(uint frame)
    {
        var pcm = PcmToPlay;

        var frames = FrameCount;

        if (pcm.Array is not { } array || frame >= frames)
            return false;

        _pcmHandle = GCHandle.Alloc(array, GCHandleType.Pinned);

        var buffer = new FAudio.FAudioBuffer
        {
            Flags = 0,
            AudioBytes = (uint)pcm.Count,
            pAudioData = _pcmHandle.AddrOfPinnedObject() + pcm.Offset,
            PlayBegin = frame,
            PlayLength = frames - frame,
            LoopBegin = _loopStartFrame,
            LoopLength = _loopEndFrame - _loopStartFrame,
            LoopCount = FAudio.FAUDIO_LOOP_INFINITE,
            pContext = IntPtr.Zero,
        };

        return FAudio.FAudioSourceVoice_SubmitSourceBuffer(_voice, ref buffer, IntPtr.Zero) == 0;
    }

    private void DestroyVoice()
    {
        if (_voice != IntPtr.Zero)
        {
            FAudio.FAudioSourceVoice_Stop(_voice, 0, 0);
            // Destroying the voice is what makes FAudio stop reading pAudioData, so the pin can
            // only be released after this call.
            FaudioEngine.Instance?.DestroyVoice(_voice);
            _voice = IntPtr.Zero;
        }

        if (_pcmHandle.IsAllocated)
            _pcmHandle.Free();
    }

    public void SetVolume(float vol)
    {
        IRadicalMusic.CurrentVolume = _volume = vol;

        if (_voice != IntPtr.Zero)
            ApplyVolume();
    }

    public float GetVolume() => _voice == IntPtr.Zero ? 0f : _volume;

    private void ApplyVolume() =>
        FAudio.FAudioVoice_SetVolume(_voice, _volume * _normalizationGain, 0);

    /// <summary>
    /// Sets the playback rate multiplier. FAudio's frequency ratio is already linear, so the
    /// log2/semitone conversion the old XNA <c>Pitch</c>-based path needed is gone.
    /// </summary>
    public void SetFreqMultiplier(double multiplier)
    {
        _frequencyRatio = Math.Clamp(multiplier, 0.50, 2.0);

        // Apply to the live voice (if any); a later Play() picks it up from _frequencyRatio.
        if (_voice != IntPtr.Zero)
            ApplyFreqMultiplier();
    }

    private void ApplyFreqMultiplier() =>
        FAudio.FAudioSourceVoice_SetFrequencyRatio(_voice, (float)_frequencyRatio, 0);
}
