#if NFMW_PREVIEW
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Audio;

/// <summary>
/// The asset preview's only sound: silence. The preview head links no audio stack, but the game
/// still asks the backend for clips and plays them unconditionally, so this answers every request
/// without touching a decoder or a device.
/// </summary>
internal sealed class NullSoundClip : ISoundClip
{
    public static readonly NullSoundClip Instance = new();

    public bool IsActive => false;

    public void Play()
    {
    }

    public void Loop()
    {
    }

    public void Stop()
    {
    }

    public ISoundClip CreateSpatialInstance(bool followPosition = false) => this;

    public void SetPosition(System.Numerics.Vector3 position)
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class NullMusic : IRadicalMusic
{
    public static readonly NullMusic Instance = new();

    private float _volume = IRadicalMusic.CurrentVolume;

    public void SetPaused(bool p0)
    {
    }

    public void Play()
    {
    }

    public void SetVolume(float vol) => _volume = vol;

    public float GetVolume() => _volume;

    public void SetFreqMultiplier(double multiplier)
    {
    }

    public void Dispose()
    {
    }
}
#endif
