using System.Buffers.Binary;
using System.Buffers.Text;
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
    public string Hwid { get; set; } = "AAAA";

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

    public bool MatchHwid(string stored, string current)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(current))
            return false;
        if (!TryBlocks(stored, out var a) || !TryBlocks(current, out var b))
            return stored == current;

        Span<bool> present = stackalloc bool[4];
        Span<bool> matched = stackalloc bool[4];

        foreach (var block in b)
        {
            var type = (int)(block & 3);
            present[type] = true;
            if (a.Contains(block))
                matched[type] = true;
        }

        if (!matched[0])
            return false;

        var categories = 0;
        var hits = 0;

        for (var i = 0; i < 4; i++)
        {
            if (present[i])
                categories++;
            if (matched[i])
                hits++;
        }

        return hits == categories || hits >= 3;
    }

    private static bool TryBlocks(string value, out uint[] blocks)
    {
        blocks = [];

        try
        {
            var bytes = Base64Url.DecodeFromChars(value);

            if (bytes.Length == 0 || bytes.Length % 4 != 0 || bytes.Length > 96)
                return false;

            blocks = new uint[bytes.Length / 4];
            for (var i = 0; i < blocks.Length; i++)
                blocks[i] = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i * 4, 4));

            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private ChaCha20Poly1305 Cipher(string info)
        => new(HKDF.DeriveKey(HashAlgorithmName.SHA256, _replayKey, 32, info: Encoding.UTF8.GetBytes(info)));
}
