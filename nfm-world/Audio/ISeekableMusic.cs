using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Audio;

internal interface ISeekableMusic : IRadicalMusic
{
    double DurationSeconds { get; }
    double PositionSeconds { get; }
    void Seek(double seconds);
}
