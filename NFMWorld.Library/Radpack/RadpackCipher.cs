using NFMWorldLibrary.Anticheat;

namespace NFMWorldLibrary.Radpack;

/// <summary>
/// Encrypted radpacks, as the archive stores and serves them: <c>RAE</c>, a version byte and the sealed
/// radpack, whose body is already compressed. An asset's content hash is always the plain radpack's.
/// </summary>
public static class RadpackCipher
{
    private const int HeaderSize = 4;

    /// <summary>How much longer a radpack is once sealed.</summary>
    public const int Overhead = HeaderSize + ReplaySeal.Overhead;

    private static ReadOnlySpan<byte> Header => "RAE\x01"u8;

    public static bool IsEncrypted(ReadOnlySpan<byte> data) => data.StartsWith("RAE"u8);

    /// <summary>Servers only.</summary>
    public static byte[] Seal(ReadOnlySpan<byte> plain)
    {
        var module = AnticheatRuntime.Assets
                     ?? throw new InvalidOperationException("Encrypting assets needs the anti-cheat server module.");

        return [.. Header, .. module.SealAsset(plain)];
    }

    /// <summary>The plain bytes of a download or stored file; anything not encrypted is returned as is.</summary>
    /// <exception cref="InvalidDataException">It is encrypted and this build cannot open it.</exception>
    public static byte[] Plain(byte[] data) => IsEncrypted(data) ? Open(data) : data;

    public static byte[] Open(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith(Header))
            throw new InvalidDataException("This asset needs a newer version of NFM World.");

        var sealedBytes = data[HeaderSize..];
        var plain = AnticheatRuntime.Assets is { } server
            ? server.OpenAsset(sealedBytes)
            : AnticheatRuntime.Client.OpenAsset(sealedBytes);

        return plain
               ?? throw new InvalidDataException("This asset can only be read by an official release of NFM World.");
    }
}
