#if WEB_AUDIO
using System.Numerics;

namespace NFMWorld.Audio.Voice;

/// <summary>Browser voice playback through per-speaker Web Audio nodes (audio.js).</summary>
public sealed class BrowserVoiceClip(int voiceId) : IVoiceClip
{
    public void Submit(short[] pcm960)
    {
        var bytes = new byte[pcm960.Length * 2];
        Buffer.BlockCopy(pcm960, 0, bytes, 0, bytes.Length);
        WebAudioBackend.StartVoiceFrame(voiceId, bytes, 0.06);
    }

    public void Tick()
    {
    }

    public void SetPosition(Vector3? emitterPosition, float gain)
    {
        if (emitterPosition is { } pos)
            WebAudioBackend.SetVoicePosition(voiceId, pos.X, pos.Y, pos.Z, gain);
        else
            WebAudioBackend.SetVoiceGain(voiceId, gain);
    }

    public void Dispose() => WebAudioBackend.StopVoice(voiceId);
}
#endif
