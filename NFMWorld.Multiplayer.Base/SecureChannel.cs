using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NFMWorldLibrary.Multiplayer;

public enum FrameStatus
{
    Ok,

    /// <summary>An authentic unreliable packet that UDP delivered twice or far too late.</summary>
    Stale,

    /// <summary>Forged, changed, or out of order on the reliable channel.</summary>
    Invalid
}

/// <summary>
/// Encrypts one connection's packets with AES-256-GCM. Each direction and each delivery channel counts
/// its own packets: a retransmitted reliable packet may arrive after hundreds of newer unreliable ones.
/// <para>Frame: marker, channel, 8-byte sequence, ciphertext, 16-byte tag.</para>
/// </summary>
public sealed class SecureChannel : IDisposable
{
    /// <summary>First byte of an encrypted frame. No opcode uses it.</summary>
    public const byte Marker = 0x7F;

    private const int HeaderSize = 10;
    private const int TagSize = 16;
    private const int WindowBits = 1024;

    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly byte _sendDirection;
    private readonly ulong[] _sent = new ulong[2];
    private ulong _nextReliable = 1;
    private ulong _newestUnreliable;
    private readonly ulong[] _window = new ulong[WindowBits / 64];

    public SecureChannel(byte[] key, bool isServer)
    {
        _send = new AesGcm(key, TagSize);
        _receive = new AesGcm(key, TagSize);
        _sendDirection = isServer ? (byte)1 : (byte)0;
    }

    /// <summary>
    /// Derives the key for one connection. The join token is what an eavesdropper lacks: every client
    /// carries the build key, and both nonces are sent in the clear.
    /// </summary>
    public static byte[] DeriveKey(byte[] guardKey, Guid joinToken, byte[] nonces)
        => HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            [.. guardKey, .. joinToken.ToByteArray()],
            32,
            nonces,
            "nfmw/gm-transport/v1"u8.ToArray()
        );

    /// <summary>Names a join token without revealing it.</summary>
    public static byte[] TokenId(Guid joinToken)
        => SHA256.HashData([.. "nfmw/token-id"u8, .. joinToken.ToByteArray()])[..16];

    /// <summary>The caller holds its send lock until the frame is queued, so frames leave in sequence.</summary>
    public byte[] Seal(ReadOnlySpan<byte> plain, bool reliable)
    {
        var channel = reliable ? 1 : 0;
        var frame = new byte[HeaderSize + plain.Length + TagSize];
        frame[0] = Marker;
        frame[1] = (byte)channel;
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(2), ++_sent[channel]);

        Span<byte> nonce = stackalloc byte[12];
        Span<byte> associated = stackalloc byte[HeaderSize + 4];
        Describe(frame, _sendDirection, nonce, associated);
        _send.Encrypt(nonce, plain, frame.AsSpan(HeaderSize, plain.Length), frame.AsSpan(HeaderSize + plain.Length), associated);

        return frame;
    }

    public FrameStatus Open(ReadOnlySpan<byte> frame, out byte[] plain)
    {
        plain = [];

        if (frame.Length < HeaderSize + TagSize || frame[0] != Marker || frame[1] > 1)
            return FrameStatus.Invalid;

        Span<byte> nonce = stackalloc byte[12];
        Span<byte> associated = stackalloc byte[HeaderSize + 4];
        Describe(frame, (byte)(1 - _sendDirection), nonce, associated);
        var output = new byte[frame.Length - HeaderSize - TagSize];

        try
        {
            _receive.Decrypt(nonce, frame[HeaderSize..^TagSize], frame[^TagSize..], output, associated);
        }
        catch (AuthenticationTagMismatchException)
        {
            return FrameStatus.Invalid;
        }

        // Only an authentic frame may move the counters.
        var sequence = BinaryPrimitives.ReadUInt64LittleEndian(frame[2..]);

        if (frame[1] == 1)
        {
            if (sequence != _nextReliable)
                return FrameStatus.Invalid;
            _nextReliable++;
        }
        else if (!AcceptUnreliable(sequence))
        {
            return FrameStatus.Stale;
        }

        plain = output;

        return FrameStatus.Ok;
    }

    private bool AcceptUnreliable(ulong sequence)
    {
        if (sequence > _newestUnreliable)
        {
            if (sequence - _newestUnreliable >= WindowBits)
                Array.Clear(_window);
            else
                for (var i = _newestUnreliable + 1; i < sequence; i++)
                    _window[i % WindowBits / 64] &= ~(1ul << (int)(i % 64));

            _newestUnreliable = sequence;
        }
        else if (_newestUnreliable - sequence >= WindowBits
                 || (_window[sequence % WindowBits / 64]
                     & (1ul
                        << (int)(sequence
                                 % 64)))
                 != 0)
        {
            return false;
        }

        _window[sequence % WindowBits / 64] |= 1ul << (int)(sequence % 64);

        return true;
    }

    private static void Describe(ReadOnlySpan<byte> frame, byte direction, Span<byte> nonce, Span<byte> associated)
    {
        nonce.Clear();
        nonce[0] = direction;
        nonce[1] = frame[1];
        frame.Slice(2, 8).CopyTo(nonce[4..]);
        frame[..HeaderSize].CopyTo(associated);
        BinaryPrimitives.WriteInt32LittleEndian(associated[HeaderSize..], Protocol.Version);
    }

    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
    }
}
