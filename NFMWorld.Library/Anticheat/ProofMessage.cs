using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NFMWorldLibrary.Anticheat;

/// <summary>The exact bytes each proof covers, shared by the side that makes it and the side that checks it.</summary>
public static class ProofMessage
{
    public const int NonceSize = 32;

    public static byte[] Handshake(
        ReadOnlySpan<byte> serverNonce,
        ReadOnlySpan<byte> clientNonce,
        int version,
        string buildId,
        ushort flags,
        ReadOnlySpan<byte> transportKeyId
    )
        => Join(serverNonce, clientNonce, Int(version), Encoding.UTF8.GetBytes(buildId), Int(flags), transportKeyId);

    public static byte[] Heartbeat(ReadOnlySpan<byte> nonce, ushort flags, long clientMs)
        => Join(nonce, Int(flags), Long(clientMs), default, default, default);

    /// <summary>A guarded HTTP request: the nonce, the flags and every field the request carries.</summary>
    public static byte[] Request(ReadOnlySpan<byte> nonce, ushort flags, params ReadOnlySpan<string> fields)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (var field in fields)
        {
            var bytes = Encoding.UTF8.GetBytes(field);
            hash.AppendData(Int(bytes.Length));
            hash.AppendData(bytes);
        }

        return Join(nonce, Int(flags), hash.GetHashAndReset(), default, default, default);
    }

    // Length-prefixed, so no field can borrow bytes from its neighbour.
    private static byte[] Join(
        ReadOnlySpan<byte> a,
        ReadOnlySpan<byte> b,
        ReadOnlySpan<byte> c,
        ReadOnlySpan<byte> d,
        ReadOnlySpan<byte> e,
        ReadOnlySpan<byte> f
    )
        => [.. Int(a.Length), .. a, .. Int(b.Length), .. b, .. Int(c.Length), .. c, .. Int(d.Length), .. d, .. Int(e.Length), .. e,
            .. Int(f.Length), .. f];

    private static byte[] Int(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);

        return bytes;
    }

    private static byte[] Long(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);

        return bytes;
    }
}
