using System.Buffers.Text;
using System.Runtime.InteropServices;
using System.Text;

namespace NFMWorldLibrary.Anticheat;

/// <summary>The client guard. Every native call returns a negative number on failure.</summary>
internal sealed unsafe partial class NativeAnticheat : IAnticheat
{
    private const int ProofSize = 32;
    private const int KeySize = 32;

    static NativeAnticheat() => NativeGuardLibrary.Register();

    private NativeAnticheat(string buildId, ulong memoryKey)
    {
        BuildId = buildId;
        MemoryKey = memoryKey | 1;
    }

    /// <summary>Loads and starts the module, or returns null when this build has none.</summary>
    public static NativeAnticheat? TryLoad(out string? error)
    {
        error = null;

        try
        {
            var result = nfmw_guard_init(AppContext.BaseDirectory);

            if (result < 0)
            {
                error = $"nfmw_guard_init returned {result}";

                return null;
            }

            Span<byte> id = stackalloc byte[128];
            int length;
            fixed (byte* p = id)
                length = nfmw_guard_build_id(p, id.Length);

            if (length <= 0)
            {
                error = $"nfmw_guard_build_id returned {length}";

                return null;
            }

            return new NativeAnticheat(Encoding.UTF8.GetString(id[..length]), nfmw_guard_memory_key());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            error = ex.Message;

            return null;
        }
    }

    public bool Available => true;
    public string BuildId { get; }
    public string? UnavailableReason => null;
    public GuardFlags Flags => (GuardFlags)nfmw_guard_flags();
    public ulong MemoryKey { get; }

    public string Hwid
    {
        get
        {
            Span<byte> buffer = stackalloc byte[96];
            int length;
            fixed (byte* p = buffer)
                length = nfmw_guard_hwid(p, buffer.Length);

            return length > 0 ? Base64Url.EncodeToString(buffer[..length]) : "";
        }
    }

    public byte[] Prove(string purpose, ReadOnlySpan<byte> message)
    {
        var output = new byte[ProofSize];
        fixed (byte* m = message)
        fixed (byte* o = output)
            Check(nfmw_guard_prove(purpose, m, message.Length, o));

        return output;
    }

    public byte[] DeriveKey(string purpose, ReadOnlySpan<byte> salt)
    {
        var output = new byte[KeySize];
        fixed (byte* s = salt)
        fixed (byte* o = output)
            Check(nfmw_guard_derive_key(purpose, s, salt.Length, o));

        return output;
    }

    public byte[] SealReplay(ReadOnlySpan<byte> plain)
    {
        var output = new byte[plain.Length + ReplaySeal.Overhead];
        fixed (byte* p = plain)
        fixed (byte* o = output)
            Check(nfmw_guard_seal(p, plain.Length, o, output.Length));

        return output;
    }

    public byte[]? OpenReplay(ReadOnlySpan<byte> data)
    {
        if (data.Length < ReplaySeal.Overhead)
            return null;

        var output = new byte[data.Length - ReplaySeal.Overhead];

        fixed (byte* d = data)
        fixed (byte* o = output)
            return nfmw_guard_open(d, data.Length, o, output.Length) == output.Length ? output : null;
    }

    public byte[]? OpenAsset(ReadOnlySpan<byte> data)
    {
        if (data.Length < ReplaySeal.Overhead)
            return null;

        var output = new byte[data.Length - ReplaySeal.Overhead];

        fixed (byte* d = data)
        fixed (byte* o = output)
            return nfmw_guard_open_asset(d, data.Length, o, output.Length) == output.Length ? output : null;
    }

    /// <summary>Hands the page's file hashes to the guard, which compares them with the signed list. Browser only.</summary>
    public static void CheckWebFiles(byte[] manifest, string hashes)
    {
        fixed (byte* m = manifest)
            nfmw_guard_web_manifest(m, manifest.Length, hashes, Encoding.UTF8.GetByteCount(hashes));
    }

    private static void Check(int result)
    {
        if (result < 0)
            throw new InvalidOperationException($"The anti-cheat module failed ({result}).");
    }

    [LibraryImport(NativeGuardLibrary.Client, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int nfmw_guard_init(string baseDirectory);

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial int nfmw_guard_build_id(byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial ushort nfmw_guard_flags();

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial ulong nfmw_guard_memory_key();

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial int nfmw_guard_hwid(byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Client, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int nfmw_guard_prove(string purpose, byte* message, int length, byte* output);

    [LibraryImport(NativeGuardLibrary.Client, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int nfmw_guard_derive_key(string purpose, byte* salt, int length, byte* output);

    [LibraryImport(NativeGuardLibrary.Client, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int nfmw_guard_web_manifest(byte* manifest, int length, string hashes, int hashesLength);

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial int nfmw_guard_seal(byte* plain, int length, byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial int nfmw_guard_open(byte* data, int length, byte* output, int capacity);

    [LibraryImport(NativeGuardLibrary.Client)]
    private static partial int nfmw_guard_open_asset(byte* data, int length, byte* output, int capacity);
}

/// <summary>Sizes of a sealed replay: a 12-byte nonce in front and a 16-byte tag behind the ciphertext.</summary>
internal static class ReplaySeal
{
    public const int Overhead = 12 + 16;
}
