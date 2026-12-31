using System.IO.Compression;
using System.Runtime.InteropServices;

namespace NFMWorldLibrary.Util;

/// <summary>
/// Compresses with Zstandard. .NET's own API throws in the browser, although its runtime pack has the
/// library, so that build links and calls it directly (<c>NFMWorld.Browser.Zstd.targets</c>).
/// </summary>
internal static unsafe partial class Zstd
{
    internal static byte[] Compress(ReadOnlySpan<byte> source, int level)
    {
        if (OperatingSystem.IsBrowser())
        {
            var target = new byte[checked((int)ZSTD_compressBound((nuint)source.Length))];

            fixed (byte* from = source, to = target)
                return target[..Check(ZSTD_compress(to, (nuint)target.Length, from, (nuint)source.Length, level))];
        }

        var buffer = new byte[checked((int)ZstandardEncoder.GetMaxCompressedLength(source.Length))];

        if (!ZstandardEncoder.TryCompress(source, buffer, out var written, level, windowLog2: 0))
            throw new InvalidDataException("Zstandard compression failed.");

        return buffer[..written];
    }

    /// <summary>
    /// Decompresses to exactly <paramref name="length"/> bytes. The caller stores the length and has to
    /// check it against a limit, because it sizes the allocation.
    /// </summary>
    internal static byte[] Decompress(ReadOnlySpan<byte> source, int length)
    {
        var target = new byte[length];
        int written;

        if (OperatingSystem.IsBrowser())
        {
            fixed (byte* from = source, to = target)
                written = Check(ZSTD_decompress(to, (nuint)length, from, (nuint)source.Length));
        }
        else if (!ZstandardDecoder.TryDecompress(source, target, out written))
        {
            throw new InvalidDataException("Zstandard data is damaged.");
        }

        return written == length
            ? target
            : throw new InvalidDataException($"Zstandard data holds {written} bytes instead of {length}.");
    }

    private static int Check(nuint result) => ZSTD_isError(result) == 0
        ? (int)result
        : throw new InvalidDataException("Zstandard data is damaged.");

    private const string Library = "libzstd";

    [LibraryImport(Library)]
    private static partial nuint ZSTD_compressBound(nuint length);

    [LibraryImport(Library)]
    private static partial nuint ZSTD_compress(byte* target, nuint capacity, byte* source, nuint length, int level);

    [LibraryImport(Library)]
    private static partial nuint ZSTD_decompress(byte* target, nuint capacity, byte* source, nuint length);

    [LibraryImport(Library)]
    private static partial uint ZSTD_isError(nuint result);
}
