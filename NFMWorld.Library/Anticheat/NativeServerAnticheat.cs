using System.Buffers.Text;
using System.Runtime.InteropServices;

namespace NFMWorldLibrary.Anticheat;

internal sealed unsafe partial class NativeServerAnticheat : IServerAnticheat
{
    static NativeServerAnticheat() => NativeGuardLibrary.Register();

    private NativeServerAnticheat()
    {
    }

    public static NativeServerAnticheat? TryLoad(out string? error)
    {
        error = null;

        try
        {
            var result = nfmw_server_init();

            if (result >= 0)
                return new NativeServerAnticheat();

            error = $"nfmw_server_init returned {result}";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            error = ex.Message;
        }

        return null;
    }

    public bool Available => true;

    public bool Verify(string buildId, string purpose, ReadOnlySpan<byte> message, ReadOnlySpan<byte> proof)
    {
        if (proof.Length != 32)
            return false;

        fixed (byte* m = message)
        fixed (byte* p = proof)
            return nfmw_server_verify(buildId, purpose, m, message.Length, p) == 1;
    }

    public byte[] DeriveKey(string purpose, ReadOnlySpan<byte> salt)
    {
        var output = new byte[32];

        fixed (byte* s = salt)
        fixed (byte* o = output)
            if (nfmw_server_derive_key(purpose, s, salt.Length, o) is < 0 and var result)
                throw new InvalidOperationException($"The anti-cheat server module failed ({result}).");

        return output;
    }

    public byte[]? OpenReplay(ReadOnlySpan<byte> data)
    {
        if (data.Length < ReplaySeal.Overhead)
            return null;

        var output = new byte[data.Length - ReplaySeal.Overhead];

        fixed (byte* d = data)
        fixed (byte* o = output)
            return nfmw_server_open(d, data.Length, o, output.Length) == output.Length ? output : null;
    }

    public byte[] SealAsset(ReadOnlySpan<byte> plain)
    {
        var output = new byte[plain.Length + ReplaySeal.Overhead];

        fixed (byte* p = plain)
        fixed (byte* o = output)
            if (nfmw_server_seal_asset(p, plain.Length, o, output.Length) is var result && result != output.Length)
                throw new InvalidOperationException($"The anti-cheat server module failed ({result}).");

        return output;
    }

    public byte[]? OpenAsset(ReadOnlySpan<byte> data)
    {
        if (data.Length < ReplaySeal.Overhead)
            return null;

        var output = new byte[data.Length - ReplaySeal.Overhead];

        fixed (byte* d = data)
        fixed (byte* o = output)
            return nfmw_server_open_asset(d, data.Length, o, output.Length) == output.Length ? output : null;
    }

    public bool MatchHwid(string stored, string current)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(current))
            return false;

        try
        {
            var a = Base64Url.DecodeFromChars(stored);
            var b = Base64Url.DecodeFromChars(current);

            fixed (byte* pa = a)
            fixed (byte* pb = b)
                return nfmw_server_hwid_match(pa, a.Length, pb, b.Length) == 1;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [LibraryImport(NativeGuardLibrary.Server)]
    private static partial int nfmw_server_init();

    [LibraryImport(NativeGuardLibrary.Server, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int nfmw_server_verify(string buildId, string purpose, byte* message, int length, byte* proof);

    [LibraryImport(NativeGuardLibrary.Server, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int nfmw_server_derive_key(string purpose, byte* salt, int length, byte* output);

    [LibraryImport(NativeGuardLibrary.Server)]
    private static partial int nfmw_server_open(byte* data, int length, byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Server)]
    private static partial int nfmw_server_open_asset(byte* data, int length, byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Server)]
    private static partial int nfmw_server_seal_asset(byte* plain, int length, byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Server)]
    private static partial int nfmw_server_hwid_match(byte* stored, int storedLength, byte* current, int currentLength);
}
