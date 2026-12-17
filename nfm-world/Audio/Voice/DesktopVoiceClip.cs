using System.Numerics;
using System.Runtime.InteropServices;
using NFMWorld.Audio.FAudioBindings;

namespace NFMWorld.Audio.Voice;

/// <summary>A streaming FAudio source voice fed one 20 ms PCM frame at a time.</summary>
public sealed class DesktopVoiceClip : IVoiceClip
{
    private readonly Queue<(short[] Pcm, GCHandle Pin)> _submitted = new();
    private IntPtr _voice;
    private bool _started;
    private bool _disposed;

    public bool IsAvailable => _voice != IntPtr.Zero;

    public DesktopVoiceClip()
    {
        _voice = FaudioEngine.Instance?.CreateSourceVoice(48000, 1) ?? IntPtr.Zero;
    }

    public void Submit(short[] pcm960)
    {
        if (_disposed || _voice == IntPtr.Zero)
            return;
        var pin = GCHandle.Alloc(pcm960, GCHandleType.Pinned);
        var buffer = new FAudio.FAudioBuffer
        {
            Flags = 0,
            AudioBytes = (uint)(pcm960.Length * sizeof(short)),
            pAudioData = pin.AddrOfPinnedObject(),
            PlayBegin = 0,
            PlayLength = 0,
            LoopBegin = 0,
            LoopLength = 0,
            LoopCount = 0,
            pContext = IntPtr.Zero
        };

        if (FAudio.FAudioSourceVoice_SubmitSourceBuffer(_voice, ref buffer, IntPtr.Zero) != 0)
        {
            pin.Free();

            return;
        }

        _submitted.Enqueue((pcm960, pin));

        if (!_started)
        {
            FAudio.FAudioSourceVoice_Start(_voice, 0, 0);
            _started = true;
        }
    }

    public void Tick()
    {
        if (_disposed || _voice == IntPtr.Zero)
            return;
        FAudio.FAudioSourceVoice_GetState(_voice, out var state, FAudio.FAUDIO_VOICE_NOSAMPLESPLAYED);
        var played = _submitted.Count - state.BuffersQueued;

        while (played > 0 && _submitted.Count > 0)
        {
            _submitted.Dequeue().Pin.Free();
            played--;
        }
    }

    public void SetPosition(Vector3? emitterPosition, float gain)
    {
        if (_disposed || _voice == IntPtr.Zero)
            return;
        var engine = FaudioEngine.Instance;

        if (engine is null)
            return;
        var pos = emitterPosition ?? SpatialAudio.ListenerPosition;
        engine.ApplySpatial(_voice, SpatialAudio.ListenerPosition, SpatialAudio.ListenerForward, SpatialAudio.ListenerUp, pos);
        FAudio.FAudioVoice_SetVolume(_voice, gain, 0);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var engine = FaudioEngine.Instance;

        if (_voice != IntPtr.Zero)
        {
            engine?.DestroyVoice(_voice);
            _voice = IntPtr.Zero;
        }

        while (_submitted.Count > 0)
            _submitted.Dequeue().Pin.Free();
    }
}
