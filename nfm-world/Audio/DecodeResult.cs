using Maxine.Extensions.Collections;

namespace NFMWorld.Audio;

/// <summary>
/// Channel layout of decoded PCM - the game's own replacement for XNA's
/// <c>Microsoft.Xna.Framework.Audio.AudioChannels</c> (Milestone 7). Values match XNA's (mono 1,
/// stereo 2) because consumers cast straight to <see cref="int"/> for FAudio and the tempo
/// stretcher, so the numbers are part of the contract.
/// </summary>
public enum AudioChannels
{
    Mono = 1,
    Stereo = 2,
}

/// <summary>
/// Decoded PCM and the frame its playback loop starts at.
/// </summary>
public struct DecodeResult(
    DisposableArraySegment<byte> pcmData,
    int sampleRate,
    AudioChannels channels,
    bool pooled,
    uint loopStartFrame = 0
)
    : IDisposable
{
    public DisposableArraySegment<byte> PcmData = pcmData;
    public readonly int SampleRate = sampleRate;
    public readonly AudioChannels Channels = channels;
    public readonly uint LoopStartFrame = loopStartFrame;
    public uint FrameCount => PcmData.Count == 0 ? 0 : (uint)(PcmData.Count / (sizeof(short) * (int)Channels));

    public void Dispose()
    {
        if (pooled && PcmData.Array is { } arr)
        {
            PcmData.Dispose();
        }
    }
}
