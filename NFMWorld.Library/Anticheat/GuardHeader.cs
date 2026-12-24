using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace NFMWorldLibrary.Anticheat;

/// <summary>
/// The guard's proof on an Archive request: build, nonce, flags and proof, joined by dots. The proof
/// covers the nonce, the flags and the fields the request carries.
/// </summary>
public static class GuardHeader
{
    public const string Name = "X-Nfmw-Guard";

    public static string Create(IAnticheat guard, string purpose, byte[] nonce, params ReadOnlySpan<string> fields)
    {
        var flags = (ushort)guard.Flags;
        var proof = guard.Prove(purpose, ProofMessage.Request(nonce, flags, fields));

        return string.Join(
            '.',
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes(guard.BuildId)),
            Base64Url.EncodeToString(nonce),
            flags.ToString(CultureInfo.InvariantCulture),
            Base64Url.EncodeToString(proof)
        );
    }

    public static bool TryParse(string? header, out string buildId, out byte[] nonce, out ushort flags, out byte[] proof)
    {
        (buildId, nonce, flags, proof) = ("", [], 0, []);

        if (header is not { Length: > 0 and < 1024 } || header.Split('.') is not [var id, var n, var f, var p])
            return false;

        try
        {
            buildId = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(id));
            nonce = Base64Url.DecodeFromChars(n);
            proof = Base64Url.DecodeFromChars(p);
        }
        catch (FormatException)
        {
            return false;
        }

        return ushort.TryParse(f, NumberStyles.None, CultureInfo.InvariantCulture, out flags);
    }
}
