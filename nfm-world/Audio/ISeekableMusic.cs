using NFMWorld.DriverInterface.DriverInterface;
using NFMWorldLibrary;

namespace NFMWorld.Audio;

internal interface ISeekableMusic : IRadicalMusic
{
    double DurationSeconds { get; }
    double PositionSeconds { get; }

    /// <summary>The track's length before any tempo change.</summary>
    double SourceDurationSeconds { get; }

    void Seek(double seconds);

    /// <summary>Loops between two times of the original track; null restores the track's own loop.</summary>
    void SetLoop(MusicLoop? loop);
}
