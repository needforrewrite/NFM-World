using System.Security.Cryptography;
using System.Text;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// Encrypts the bodies of the signed calls between the lobby and its game masters: they carry join
/// tokens, and the link may be plain HTTP. The key comes from the pair's HMAC secret and a random value
/// per request, so no two bodies share a key. Sign the encrypted body; verify it before opening it.
/// </summary>
public static class SecureHttpBody
{
    /// <summary>Carries the request's random value. The response is tied to the same one.</summary>
    public const string NonceHeader = "X-Nfmw-Nonce";

    private const int NonceSize = 32;
    private const int TagSize = 16;

    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(NonceSize);

    /// <summary>The nonce a request declared, or null when it is missing or malformed.</summary>
    public static byte[]? ParseNonce(string? header)
    {
        var nonce = new byte[NonceSize];

        return header is not null
               && Convert.TryFromBase64String(header, nonce, out var length)
               && length
               == NonceSize ? nonce : null;
    }

    public static byte[] SealRequest(byte[] secret, string path, byte[] nonce, ReadOnlySpan<byte> body)
        => Seal(secret, "request" + path, nonce, body);

    public static byte[]? OpenRequest(byte[] secret, string path, byte[] nonce, ReadOnlySpan<byte> data)
        => Open(secret, "request" + path, nonce, data);

    public static byte[] SealResponse(byte[] secret, string path, byte[] nonce, int status, ReadOnlySpan<byte> body)
        => Seal(secret, $"response{path}/{status}", nonce, body);

    public static byte[]? OpenResponse(byte[] secret, string path, byte[] nonce, int status, ReadOnlySpan<byte> data)
        => Open(secret, $"response{path}/{status}", nonce, data);

    private static AesGcm Cipher(byte[] secret, string use, byte[] nonce)
        => new(
            HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, nonce, Encoding.UTF8.GetBytes("nfmw/gm-api/v1/" + use)),
            TagSize
        );

    private static byte[] Seal(byte[] secret, string use, byte[] nonce, ReadOnlySpan<byte> body)
    {
        var output = new byte[body.Length + TagSize];
        using var cipher = Cipher(secret, use, nonce);
        // The key is used once, so the cipher's own nonce can stay zero.
        cipher.Encrypt(stackalloc byte[12], body, output.AsSpan(0, body.Length), output.AsSpan(body.Length));

        return output;
    }

    private static byte[]? Open(byte[] secret, string use, byte[] nonce, ReadOnlySpan<byte> data)
    {
        if (data.Length < TagSize)
            return null;

        var output = new byte[data.Length - TagSize];
        using var cipher = Cipher(secret, use, nonce);

        try
        {
            cipher.Decrypt(stackalloc byte[12], data[..^TagSize], data[^TagSize..], output);

            return output;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }
}
