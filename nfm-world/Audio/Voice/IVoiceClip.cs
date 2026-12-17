using System.Numerics;

namespace NFMWorld.Audio.Voice;

public interface IVoiceClip : IDisposable
{
    void Submit(short[] pcm960);
    void Tick();
    void SetPosition(Vector3? emitterPosition, float gain);
}
