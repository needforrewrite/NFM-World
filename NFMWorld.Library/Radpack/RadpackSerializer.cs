using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using TightPack;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Navigation;

namespace NFMWorldLibrary.Radpack;

public static class RadpackSerializer
{
    // Set in the type byte when the body is its unpacked length and one zstd frame. Radpacks from
    // before are bare deflate, and builds from before refuse the byte as an unknown type.
    private const byte ZstdFlag = 0x80;

    private const int HeaderSize = 4;

    /// <summary>The header of a zstd radpack: magic, type byte and unpacked length.</summary>
    public const int ZstdHeaderSize = HeaderSize + sizeof(int);

    public static void Serialize(RadpackAsset asset, IBufferWriter<byte> writer)
    {
        var body = TightPackSerializer.Serialize<RadpackAsset>(asset);
        var head = writer.GetSpan(ZstdHeaderSize);
        "RAD"u8.CopyTo(head);
        head[3] = (byte)((byte)asset.Metadata.Type | ZstdFlag);
        BinaryPrimitives.WriteInt32LittleEndian(head[HeaderSize..], body.Length);
        writer.Advance(ZstdHeaderSize);
        writer.Write(Zstd.Compress(body, CompressionLevel(body.Length)));
    }

    // Large packages are mostly music, which no level shrinks: 64 MB of it takes 12 s at 19 and 0.05 s at 12.
    private static int CompressionLevel(int length) => OperatingSystem.IsBrowser() || length > 4 * 1024 * 1024 ? 12 : 19;

    /// <summary>The declared type of a plain radpack, without reading its body.</summary>
    public static bool TryReadType(ReadOnlySpan<byte> data, out RadpackType type)
    {
        type = data.Length < HeaderSize ? default : (RadpackType)(data[3] & ~ZstdFlag);

        return data.Length >= HeaderSize && data.StartsWith("RAD"u8) && type <= RadpackType.Max;
    }

    public static bool IsZstd(ReadOnlySpan<byte> data)
        => data.Length >= ZstdHeaderSize && data.StartsWith("RAD"u8) && (data[3] & ZstdFlag) != 0;

    /// <summary>The SHA-256 of a zstd radpack's magic, type byte and unpacked body.</summary>
    internal static string HashUnpacked(ReadOnlySpan<byte> data)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(data[..HeaderSize]);
        hash.AppendData(Unpack(data, RadpackLimits.MaxDecompressedBytes));

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static byte[] Unpack(ReadOnlySpan<byte> data, int maxDecompressedBytes)
    {
        if (!IsZstd(data))
            return Deflate.Decompress(data[HeaderSize..], maxDecompressedBytes);

        var length = BinaryPrimitives.ReadInt32LittleEndian(data[HeaderSize..]);

        if (length < 0 || length > maxDecompressedBytes)
            throw new InvalidDataException($"Decompressed payload exceeds {maxDecompressedBytes} bytes");

        return Zstd.Decompress(data[ZstdHeaderSize..], length);
    }

    public static RadpackAsset Deserialize(ReadOnlySpan<byte> data)
        => Deserialize(data, RadpackLimits.MaxCompressedBytes, RadpackLimits.MaxDecompressedBytes);

    /// <summary>
    /// Deserializes an asset that arrived from an untrusted source, capping both the compressed
    /// and the decompressed size. The header is tiny relative to the payload it can expand to,
    /// so the decompression ceiling has to be enforced while reading rather than afterwards.
    /// </summary>
    public static RadpackAsset Deserialize(ReadOnlySpan<byte> data, int maxDecompressedBytes)
        => Deserialize(data, RadpackLimits.MaxCompressedBytes, maxDecompressedBytes);

    public static RadpackAsset Deserialize(ReadOnlySpan<byte> data, int maxCompressedBytes, int maxDecompressedBytes)
    {
        if (RadpackCipher.IsEncrypted(data))
        {
            if (data.Length - RadpackCipher.Overhead > maxCompressedBytes)
                throw new InvalidDataException($"Radpack exceeds {maxCompressedBytes} compressed bytes");

            data = RadpackCipher.Open(data);
        }

        if (data.Length > maxCompressedBytes)
            throw new InvalidDataException($"Radpack exceeds {maxCompressedBytes} compressed bytes");

        if (!data.StartsWith("RAD"u8) || data.Length < HeaderSize)
        {
            throw new InvalidDataException("Not a Radpack asset");
        }

        if (!TryReadType(data, out var declared))
        {
            throw new InvalidDataException($"Radpack declares unknown type {(byte)declared}");
        }

        var decompData = Unpack(data, maxDecompressedBytes);
        RadpackAsset? result;

        try
        {
            result = TightPackSerializer.Deserialize<RadpackAsset>(decompData);
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException("Radpack payload could not be read", ex);
        }

        if (result == null || result.Metadata == null)
        {
            throw new InvalidDataException("Radpack payload could not be read");
        }

        if (!RadpackTypes.MatchesPayload(declared, result))
        {
            throw new InvalidDataException(
                $"Radpack declares {declared} but contains a {result.GetType().Name}"
            );
        }

        // The type byte is the authority: a payload's own union tag only selects how to read it,
        // and one payload type (Rad3d) is shared by cars, stage pieces and wheels.
        result.Metadata.Type = declared;
        RadpackTypes.ValidatePayload(result);
        if (result is RadpackStage { LegacyMusic: not null } track)
            track.Stage.EmbeddedMusic = track.LegacyMusic;

        return result;
    }

    /// <summary>Equivalent to the sequence overload, with an output ceiling.</summary>
    public static RadpackAsset Deserialize(ReadOnlySequence<byte> data, int maxDecompressedBytes)
        => Deserialize(data.ToArray(), maxDecompressedBytes);
}

/// <summary>
/// Maps between the radpack header type and the payload type that may carry it.
/// </summary>
public static class RadpackTypes
{
    /// <summary>Whether <paramref name="payload"/> is a legal body for the declared type.</summary>
    public static bool MatchesPayload(RadpackType declared, RadpackAsset payload)
        => payload switch
        {
            RadpackStage => declared == RadpackType.Track,
            RadpackRad3d => declared is RadpackType.Car
                or RadpackType.TrackPiece
                or RadpackType.Wheel
                or RadpackType.Skin,
            RadpackTexture => declared == RadpackType.Texture,
            RadpackLua => declared == RadpackType.LuaScript,
            RadpackGamemode => declared == RadpackType.GamemodePackage,
            RadpackAiPlugin => declared == RadpackType.AiPackage,
            RadpackCampaign => declared == RadpackType.Campaign,
            _ => false
        };

    /// <summary>
    /// Rejects a payload that is readable but cannot be used, so a corrupt package fails where it
    /// is loaded instead of silently behaving as an empty one.
    /// </summary>
    public static void ValidatePayload(RadpackAsset asset)
    {
        if (asset is RadpackGamemode { Assembly: var assembly } && !IsManagedAssembly(assembly))
            throw new InvalidDataException("The gamemode package does not contain a .NET assembly");
        if (asset is RadpackAiPlugin { Assembly: var ai } && !IsManagedAssembly(ai))
            throw new InvalidDataException("The AI package does not contain a .NET assembly");
        if (asset is RadpackCampaign { Text.Length: > RadpackCampaign.MaxTextLength })
            throw new InvalidDataException("The campaign is too large");
    }

    /// <summary>Checks the DOS/PE signature without loading or executing anything.</summary>
    public static bool IsManagedAssembly(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 0x40 || bytes[0] != 'M' || bytes[1] != 'Z')
            return false;

        var peOffset = BitConverter.ToInt32(bytes[0x3C..0x40]);

        return peOffset > 0
               && peOffset <= bytes.Length - 4
               && bytes[peOffset] == 'P'
               && bytes[peOffset + 1] == 'E'
               && bytes[peOffset + 2] == 0
               && bytes[peOffset + 3] == 0;
    }
}

[TightPackable]
[TightPackUnion(0, typeof(RadpackStage))]
[TightPackUnion(1, typeof(RadpackRad3d))]
[TightPackUnion(2, typeof(RadpackTexture))]
[TightPackUnion(3, typeof(RadpackLua))]
// Appended: older payload tags keep their numbers so existing packages stay readable.
[TightPackUnion(4, typeof(RadpackGamemode))]
[TightPackUnion(5, typeof(RadpackStage))]
[TightPackUnion(6, typeof(RadpackAiPlugin))]
[TightPackUnion(7, typeof(RadpackCampaign))]
public abstract partial class RadpackAsset
{
    [TightPackOrder(0)] public required RadpackMetadata Metadata { get; set; }
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackMetadata
{
    [TightPackOrder(0)] public required string Name { get; init; }
    [TightPackOrder(1)] public string? Description { get; init; }
    [TightPackOrder(2)] public required DateTimeOffset CreationDate { get; init; }

    [TightPackIgnore] public RadpackType Type { get; set; }
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackStage : RadpackAsset
{
    [TightPackOrder(1)] public required StageLoader Stage;

    // no longer used, but kept for compatibility with older radpacks that still have it
    [TightPackOrder(2)] public Dictionary<string, byte[]>? LegacyMusic;
}

public enum LuaScriptKind : byte
{
    Gamemode,
    Ai
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackLua : RadpackAsset
{
    [TightPackOrder(1)] public required LuaScriptKind Kind;

    /// <summary>
    /// The files, with path separator replaced with .
    /// </summary>
    [TightPackOrder(2)] public required Dictionary<string, string> Files;
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackRad3d : RadpackAsset
{
    [TightPackOrder(1)] public required Rad3d Rad;
}

[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackTexture : RadpackAsset
{
    // Was [BrotliFormatter], which is a native call and throws on the browser. Plain bytes instead:
    // an image is already compressed, so the outer deflate stream carries it at almost its own size
    // and the per-field layer was buying little over the format's own compression.
    [TightPackOrder(1)] public required byte[] RawData;

    [TightPackOrder(2)] public RadTextureFormat TextureFormat;
}

/// <summary>
/// A native gamemode package: one managed assembly, loaded through the plugin sandbox like a
/// <c>gamemode.dll</c>. Never extracted and never executed by browsing.
/// </summary>
[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackGamemode : RadpackAsset
{
    [TightPackOrder(1)] public required byte[] Assembly;
}

/// <summary>An AI package, loaded through the plugin sandbox like an <c>ai.dll</c>.</summary>
[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackAiPlugin : RadpackAsset
{
    [TightPackOrder(1)] public required byte[] Assembly;
}

/// <summary>A campaign file. It names its cars, stages and plugins rather than carrying them.</summary>
[TightPackable(GenerateType.VersionTolerant)]
public partial class RadpackCampaign : RadpackAsset
{
    public const int MaxTextLength = 256 * 1024;

    [TightPackOrder(1)] public required string Text;
}

public enum RadTextureFormat : byte
{
    Png,
    Dds
}

/// <summary>
/// The header byte of a radpack. New kinds are appended; the numbers of existing kinds are
/// part of the on-disk format and must not change.
/// </summary>
public enum RadpackType : byte
{
    Track,
    Car,
    TrackPiece,
    Texture,
    Campaign,
    Wheel,
    LuaScript,
    GamemodePackage,
    AiPackage,
    Skin,
    Max = Skin
}
