using System.Buffers.Binary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using TightPack;

namespace NFMWorldLibrary.Files;

/// <summary>What a race replay is, readable without unpacking the recording.</summary>
[TightPackable(GenerateType.VersionTolerant)]
public sealed partial class RaceReplayHeader
{
    [TightPackOrder(0)] public required int Version { get; set; }

    /// <summary>The stage id, <c>archive/&lt;sha256&gt;</c> for a published stage.</summary>
    [TightPackOrder(1)]
    public required string Stage { get; set; }

    [TightPackOrder(2)] public required string StageTitle { get; set; }
    [TightPackOrder(3)] public required string Gamemode { get; set; }
    [TightPackOrder(4)] public required long RecordedAtUnixMs { get; set; }
    [TightPackOrder(5)] public required int Ticks { get; set; }
    [TightPackOrder(6)] public required string[] Racers { get; set; }
}

[TightPackable(GenerateType.VersionTolerant)]
public sealed partial class RaceReplayBody
{
    /// <summary>Null for a published stage: its id already names exactly one version of it.</summary>
    [TightPackOrder(0)]
    public StageLoader? Stage { get; set; }

    [TightPackOrder(1)] public required RaceReplayCar[] Cars { get; set; }
    [TightPackOrder(2)] public required RaceReplayDamage[] Damage { get; set; }
    [TightPackOrder(3)] public required RaceReplayCrash[] Crashes { get; set; }
    [TightPackOrder(4)] public required RaceReplayPiece[] Pieces { get; set; }

    /// <summary>Minutes until the walls close, or null when they stay put.</summary>
    [TightPackOrder(5)]
    public double? WallMinutes { get; set; }

    /// <summary>The wall clock in milliseconds, one value per sample.</summary>
    [TightPackOrder(6)]
    public byte[] WallClock { get; set; } = [];
}

[TightPackable(GenerateType.VersionTolerant)]
public sealed partial class RaceReplayCar
{
    [TightPackOrder(0)] public required string Player { get; set; }

    /// <summary>The body as it was drawn, with its paint, skin and wheels.</summary>
    [TightPackOrder(1)]
    public required Rad3d Model { get; set; }

    [TightPackOrder(2)] public CarCosmetics? Cosmetics { get; set; }
    [TightPackOrder(3)] public bool IsLocal { get; set; }

    /// <summary>Something the gamemode added, not a racer.</summary>
    [TightPackOrder(4)]
    public bool IsFake { get; set; }

    /// <summary>The first sample this car appears in.</summary>
    [TightPackOrder(5)]
    public int FirstSample { get; set; }

    /// <summary>One delta-encoded column per <see cref="RaceReplayChannel"/>.</summary>
    [TightPackOrder(6)]
    public required byte[][] Channels { get; set; }

    /// <summary>Other cars the gamemode put this player in.</summary>
    [TightPackOrder(7)]
    public Rad3d[] OtherModels { get; set; } = [];

    /// <summary>When the car changed, in order.</summary>
    [TightPackOrder(8)]
    public RaceReplaySwap[] Swaps { get; set; } = [];
}

[TightPackable]
public sealed partial class RaceReplaySwap
{
    [TightPackOrder(0)] public required int Tick { get; set; }

    /// <summary>0 for <see cref="RaceReplayCar.Model"/>, then <see cref="RaceReplayCar.OtherModels"/>.</summary>
    [TightPackOrder(1)]
    public required int Model { get; set; }

    [TightPackOrder(2)] public CarCosmetics? Cosmetics { get; set; }
}

public enum RaceReplayDamageKind : byte
{
    X,
    Y,
    Z,
    Repair
}

/// <summary>A hit that bends the car's body, or a repair that undoes them all.</summary>
[TightPackable]
public partial struct RaceReplayDamage
{
    [TightPackOrder(0)] public int Tick;
    [TightPackOrder(1)] public int Car;
    [TightPackOrder(2)] public RaceReplayDamageKind Kind;
    [TightPackOrder(3)] public int Wheel;
    [TightPackOrder(4)] public float Amount;
    [TightPackOrder(5)] public bool Grounded;
    [TightPackOrder(6)] public int RoofHits;
    [TightPackOrder(7)] public int Squash;
}

[TightPackable]
public partial struct RaceReplayCrash
{
    [TightPackOrder(0)] public int Tick;
    [TightPackOrder(1)] public int Car;
    [TightPackOrder(2)] public int FirstCar;
    [TightPackOrder(3)] public int FirstPoint;
    [TightPackOrder(4)] public int SecondCar;
    [TightPackOrder(5)] public int SecondPoint;
    [TightPackOrder(6)] public int Surface;
    [TightPackOrder(7)] public float X;
    [TightPackOrder(8)] public float Y;
    [TightPackOrder(9)] public float Z;
    [TightPackOrder(10)] public float Strength;
    [TightPackOrder(11)] public int Kind;
}

[TightPackable]
public partial struct RaceReplayPiece
{
    [TightPackOrder(0)] public int Tick;
    [TightPackOrder(1)] public StagePieceState State;
}

/// <summary>
/// A recorded online race: every car's movement, sampled three ticks apart. It is only ever kept on
/// this device, and nothing can be re-simulated from it.
/// </summary>
public sealed class RaceReplay(RaceReplayHeader header, RaceReplayBody body)
{
    public const int CurrentVersion = 1;

    /// <summary>Ticks between samples, which is the rate the original game ran at.</summary>
    public const int SampleTicks = Physics.OriginalTicksPerNewTick;

    private const int MaxHeaderBytes = 256 * 1024;

    private static ReadOnlySpan<byte> Magic => "NFMWRACE"u8;

    public RaceReplayHeader Header { get; } = header;
    public RaceReplayBody Body { get; } = body;

    public static bool IsPlayable(int version) => version == CurrentVersion;

    public byte[] ToBytes()
    {
        var header = TightPackSerializer.Serialize(Header);
        // The body holds the cars themselves, so an official build encrypts it as it does its time trials.
        var body = SavedTimeTrial.Protect(Deflate.Compress(TightPackSerializer.Serialize(Body)));
        var output = new byte[Magic.Length + sizeof(int) + header.Length + body.Length];
        Magic.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(Magic.Length), header.Length);
        header.CopyTo(output, Magic.Length + sizeof(int));
        body.CopyTo(output, output.Length - body.Length);

        return output;
    }

    /// <summary>Reads only the header. <c>Sealed</c> is true when an official build encrypted the rest.</summary>
    public static (RaceReplayHeader Header, bool Sealed) ReadHeader(Stream stream)
    {
        var start = new byte[Magic.Length + sizeof(int)];
        stream.ReadExactly(start);
        var bytes = new byte[HeaderLength(start)];
        stream.ReadExactly(bytes);
        var body = new byte[16];
        var read = stream.ReadAtLeast(body, body.Length, throwOnEndOfStream: false);

        return (ParseHeader(bytes), SavedTimeTrial.IsSealed(body.AsSpan(0, read)));
    }

    public static RaceReplay Load(ReadOnlySpan<byte> data)
    {
        var length = HeaderLength(data);
        var headerStart = Magic.Length + sizeof(int);

        if (data.Length < headerStart + length)
            throw new InvalidDataException("The race replay is cut short.");
        var header = ParseHeader(data.Slice(headerStart, length));

        if (!IsPlayable(header.Version))
            throw new InvalidDataException($"The race replay is version {header.Version}; this build plays {CurrentVersion}.");
        var packed = data[(headerStart + length)..];

        if (SavedTimeTrial.IsSealed(packed))
            packed = SavedTimeTrial.Unseal(packed, AnticheatRuntime.Client.OpenReplay)
                     ?? throw new InvalidDataException(SavedTimeTrial.SealedError);

        var body = TightPackSerializer.Deserialize<RaceReplayBody>(
            Deflate.Decompress(packed, RadpackLimits.MaxDecompressedBytes)
        );

        return new RaceReplay(header, body ?? throw new InvalidDataException("The race replay is empty."));
    }

    private static int HeaderLength(ReadOnlySpan<byte> data)
    {
        if (data.Length < Magic.Length + sizeof(int) || !data.StartsWith(Magic))
            throw new InvalidDataException("Not a race replay.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(data[Magic.Length..]);

        return length is > 0 and <= MaxHeaderBytes ? length : throw new InvalidDataException("Bad race replay header.");
    }

    private static RaceReplayHeader ParseHeader(ReadOnlySpan<byte> bytes)
        => TightPackSerializer.Deserialize<RaceReplayHeader>(bytes)
           ?? throw new InvalidDataException("Bad race replay header.");
}
