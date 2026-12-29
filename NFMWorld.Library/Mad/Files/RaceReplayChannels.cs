namespace NFMWorldLibrary.Files;

/// <summary>The values recorded per car and sample. The order is part of the file format.</summary>
public enum RaceReplayChannel
{
    X,
    Y,
    Z,
    Yaw,
    Pitch,
    Roll,
    CameraYaw,
    StaticCameraYaw,
    TravelYaw,
    VelocityX,
    VelocityY,
    VelocityZ,
    Speed,
    Power,
    Damage,
    WheelSpin,
    WheelSteer,
    Flags,
    Lap,
    Checkpoint,
    Place,
    Count
}

[Flags]
public enum RaceReplayFlags
{
    None = 0,
    Up = 1 << 0,
    Down = 1 << 1,
    Left = 1 << 2,
    Right = 1 << 3,
    Handbrake = 1 << 4,
    Mtouch = 1 << 5,
    Wtouch = 1 << 6,
    Gtouch = 1 << 7,
    BadLanding = 1 << 8,
    Wasted = 1 << 9,
    Drowned = 1 << 10,
    Grounded = 1 << 11,
    Scraping = 1 << 12,
    Skidding = 1 << 13,
    Stunting = 1 << 14
}

/// <summary>
/// A column of integers stored as differences, seven bits a byte. Neighbouring samples are close, so
/// most values take one or two bytes before the file is compressed.
/// </summary>
internal sealed class RaceReplayColumn
{
    private byte[] _bytes = new byte[256];
    private int _length;
    private int _previous;

    public void Add(int value)
    {
        if (_bytes.Length - _length < 5)
            Array.Resize(ref _bytes, _bytes.Length * 2);
        var delta = unchecked(value - _previous);
        _previous = value;

        // Zigzag, so small negative differences stay short too.
        for (var rest = unchecked((uint)((delta << 1) ^ (delta >> 31)));; rest >>= 7)
        {
            if (rest < 0x80)
            {
                _bytes[_length++] = (byte)rest;

                return;
            }

            _bytes[_length++] = (byte)(rest | 0x80);
        }
    }

    public void Repeat() => Add(_previous);

    public byte[] ToArray() => _bytes.AsSpan(0, _length).ToArray();

    public static int[] Decode(ReadOnlySpan<byte> bytes, int count)
    {
        // Every value takes at least a byte, so a corrupt count cannot ask for more memory than that.
        if (count < 0 || count > bytes.Length)
            throw new InvalidDataException("The race replay is cut short.");
        var values = new int[count];
        var position = 0;
        var previous = 0;

        for (var i = 0; i < count; i++)
        {
            var packed = 0u;

            for (var shift = 0;; shift += 7)
            {
                if (position >= bytes.Length || shift > 28)
                    throw new InvalidDataException("The race replay is damaged.");
                var next = bytes[position++];
                packed |= (uint)(next & 0x7F) << shift;

                if (next < 0x80)
                    break;
            }

            previous = unchecked(previous + ((int)(packed >> 1) ^ -(int)(packed & 1)));
            values[i] = previous;
        }

        return values;
    }
}

/// <summary>Steps per unit. Powers of two, so a round value such as full power survives exactly.</summary>
internal static class RaceReplayScale
{
    public const int Position = 16;
    public const int Angle = 64;
    public const int Velocity = 16;
}
