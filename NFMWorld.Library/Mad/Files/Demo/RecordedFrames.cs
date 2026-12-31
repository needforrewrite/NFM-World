using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Maxine.Extensions;
using NFMWorldLibrary.FixedMath;
using TightPack;

[assembly: TightPackSurrogate(typeof(FixedMathSharp.Fixed64), "rawValue", "FromRaw")]

namespace NFMWorldLibrary.Files.Demo;

/// <summary>
/// The frames of a recording as they are stored. Any change to these types changes the file format,
/// which then needs a new marker in <see cref="SavedTimeTrial"/>.
/// </summary>
[TightPackable(GenerateType.Compact)]
internal partial class RecordedFrames
{
    [TightPackDelta(2, Columns = true)] public RecordedFrame[] Frames = [];

    public static RecordedFrames From(List<CarFrame> ticks)
    {
        var frames = new RecordedFrame[ticks.Count];
        var source = CollectionsMarshal.AsSpan(ticks);
        for (var i = 0; i < frames.Length; i++)
            frames[i] = RecordedFrame.From(source[i]);

        return new RecordedFrames { Frames = frames };
    }

    public List<CarFrame> ToTicks()
    {
        var ticks = new List<CarFrame>(Frames.Length);
        foreach (ref readonly var frame in Frames.AsSpan())
            ticks.Add(frame.ToCarFrame());

        return ticks;
    }
}

/// <summary>A <see cref="CarFrame"/> in types whose members can be compared with the previous frame's.</summary>
[TightPackable(GenerateType.Compact)]
internal partial struct RecordedFrame
{
    /// <summary>An enum, so that the flags are compared bit by bit.</summary>
    public enum Flags : uint;

    public (fix64 X, fix64 Y, fix64 Z) Position;
    public (fix64 Xz, fix64 Pxy, fix64 Pzy) Rotation;
    public (fix64 A, fix64 B, fix64 C, fix64 D) Scx;
    public (fix64 A, fix64 B, fix64 C, fix64 D) Scy;
    public (fix64 A, fix64 B, fix64 C, fix64 D) Scz;
    public fix64 Power;
    public int Damage;
    public (fix64 Up, fix64 Down, fix64 Left, fix64 Right) AngularVelocities;
    public (byte Lap, ushort Checkpoint) Race;
    public (sbyte Type, fix64 Xz, fix64 Xy, fix64 Zy) Stunt;
    public fix64 Powerup;
    public fix64 Speed;
    public (fix64 Mxz, fix64 Txz) XzReadings;
    public Flags BitFlags;
    public (fix64 Cxz, fix64 StaticXz) Camera;
    public (fix64 Yaw, fix64 Pitch, fix64 Roll) Wheel;
    public (fix64 Yaw, fix64 Pitch, fix64 Roll) TurningWheel;

    public static RecordedFrame From(in CarFrame frame) => new()
    {
        Position = frame.CarPosition,
        Rotation = frame.CarRotation,
        Scx = Unpack(frame.WheelVelocities.Scx),
        Scy = Unpack(frame.WheelVelocities.Scy),
        Scz = Unpack(frame.WheelVelocities.Scz),
        Power = frame.Power,
        Damage = frame.Damage,
        AngularVelocities = frame.AngularVelocities,
        Race = frame.RacePosition,
        Stunt = frame.StuntState,
        Powerup = frame.Powerup,
        Speed = frame.Speed,
        XzReadings = frame.XzReadings,
        BitFlags = (Flags)frame.TheBitFlags.Values.Value,
        Camera = frame.CameraAngles,
        Wheel = Unpack(frame.WheelAngle),
        TurningWheel = Unpack(frame.TurningWheelAngle),
    };

    public readonly CarFrame ToCarFrame() => new()
    {
        CarPosition = Position,
        CarRotation = Rotation,
        WheelVelocities = (Pack(Scx), Pack(Scy), Pack(Scz)),
        Power = Power,
        Damage = Damage,
        AngularVelocities = AngularVelocities,
        RacePosition = Race,
        StuntState = Stunt,
        Powerup = Powerup,
        Speed = Speed,
        XzReadings = XzReadings,
        TheBitFlags = new CarFrame.BitFlags { Values = new Nibble<uint>((uint)BitFlags) },
        CameraAngles = Camera,
        WheelAngle = Pack(Wheel),
        TurningWheelAngle = Pack(TurningWheel),
    };

    private static (fix64, fix64, fix64, fix64) Unpack(InlineArray4<fix64> values)
        => (values[0], values[1], values[2], values[3]);

    private static InlineArray4<fix64> Pack((fix64 A, fix64 B, fix64 C, fix64 D) values)
    {
        var result = new InlineArray4<fix64>();
        result[0] = values.A;
        result[1] = values.B;
        result[2] = values.C;
        result[3] = values.D;

        return result;
    }

    private static (fix64, fix64, fix64) Unpack(f64Euler angle)
        => (angle.Yaw.Degrees, angle.Pitch.Degrees, angle.Roll.Degrees);

    private static f64Euler Pack((fix64 Yaw, fix64 Pitch, fix64 Roll) angle) => new(
        new f64AngleSingle { Degrees = angle.Yaw },
        new f64AngleSingle { Degrees = angle.Pitch },
        new f64AngleSingle { Degrees = angle.Roll }
    );
}
