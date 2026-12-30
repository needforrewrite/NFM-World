using System.Security.Cryptography;
using System.Text;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Library.Test.Anticheat;

/// <summary>
/// Both guard modules in managed code, with the algorithms the native ones use. The private repo
/// tests its modules against vectors from this class.
/// </summary>
public sealed class FakeGuard(string buildId = "v0.0.0-1", byte seed = 1, byte replaySeed = 9) : IAnticheat, IServerAnticheat
{
    private readonly byte[] _buildKey = Key(seed);
    private readonly byte[] _replayKey = Key(replaySeed);

    private static byte[] Key(byte seed) => SHA256.HashData([seed]);

    public bool Available => true;
    public string BuildId => buildId;
    public string? UnavailableReason => null;
    public GuardFlags Flags { get; set; }
    public ulong MemoryKey { get; init; } = 0x9E37_79B9_7F4A_7C15;

    public byte[] Prove(string purpose, ReadOnlySpan<byte> message)
        => HMACSHA256.HashData(
            HKDF.DeriveKey(HashAlgorithmName.SHA256, _buildKey, 32, info: "nfmw/proof/v1"u8.ToArray()),
            (byte[])[.. Encoding.UTF8.GetBytes(purpose), 0, .. message]
        );

    public bool Verify(string id, string purpose, ReadOnlySpan<byte> message, ReadOnlySpan<byte> proof)
        => id == buildId && CryptographicOperations.FixedTimeEquals(Prove(purpose, message), proof);

    public byte[] DeriveKey(string purpose, ReadOnlySpan<byte> salt)
        => HKDF.DeriveKey(HashAlgorithmName.SHA256, _buildKey, 32, salt.ToArray(), Encoding.UTF8.GetBytes($"nfmw/{purpose}/v1"));

    // nonce || ChaCha20-Poly1305 ciphertext || tag
    public byte[] SealReplay(ReadOnlySpan<byte> plain) => Seal("nfmw/replay/v1", plain);

    public byte[]? OpenReplay(ReadOnlySpan<byte> data) => Open("nfmw/replay/v1", data);

    private byte[] Seal(string info, ReadOnlySpan<byte> plain)
    {
        var output = new byte[12 + plain.Length + 16];
        RandomNumberGenerator.Fill(output.AsSpan(0, 12));
        using var cipher = Cipher(info);
        cipher.Encrypt(output.AsSpan(0, 12), plain, output.AsSpan(12, plain.Length), output.AsSpan(12 + plain.Length));

        return output;
    }

    private byte[]? Open(string info, ReadOnlySpan<byte> data)
    {
        if (data.Length < 28)
            return null;

        var plain = new byte[data.Length - 28];
        using var cipher = Cipher(info);

        try
        {
            cipher.Decrypt(data[..12], data[12..^16], data[^16..], plain);

            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }

    public byte[] SealAsset(ReadOnlySpan<byte> plain) => Seal("nfmw/asset/v1", plain);

    public byte[]? OpenAsset(ReadOnlySpan<byte> data) => Open("nfmw/asset/v1", data);

    private ChaCha20Poly1305 Cipher(string info)
        => new(HKDF.DeriveKey(HashAlgorithmName.SHA256, _replayKey, 32, info: Encoding.UTF8.GetBytes(info)));
}
