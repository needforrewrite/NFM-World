using System.IO.Compression;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test;

[TestClass]
public class RadpackLimitsTests
{
    // 8 MB of zeroes compresses to a few kilobytes, which is the shape of a deflate bomb.
    private static byte[] DeflateBomb(int decompressedBytes)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(new byte[decompressedBytes]);

        return output.ToArray();
    }

    [TestMethod]
    public void Deserialize_RefusesPayloadThatInflatesPastTheCap()
    {
        var compressed = DeflateBomb(8 * 1024 * 1024);
        var payload = new byte[compressed.Length + 4];
        payload[0] = (byte)'R';
        payload[1] = (byte)'A';
        payload[2] = (byte)'D';
        payload[3] = (byte)RadpackType.Car;
        compressed.CopyTo(payload, 4);

        Assert.ThrowsExactly<InvalidDataException>(() => RadpackSerializer.Deserialize(payload, maxDecompressedBytes: 1024 * 1024)
        );
    }

    private static byte[] ZstdRadpack(int declaredLength, int actualLength)
    {
        var body = new byte[1024];
        Assert.IsTrue(ZstandardEncoder.TryCompress(new byte[actualLength], body, out var written));
        var header = new byte[] { (byte)'R', (byte)'A', (byte)'D', 0x80 | (byte)RadpackType.Car, 0, 0, 0, 0 };
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), declaredLength);

        return [.. header, .. body.AsSpan(0, written)];
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1024 * 1024 + 1)]
    [DataRow(int.MaxValue)]
    [DataRow(9_999)]
    [DataRow(10_001)]
    public void ZstdRadpackWithAFalseLength_IsRefused(int declaredLength)
    {
        var payload = ZstdRadpack(declaredLength, 10_000);

        Assert.ThrowsExactly<InvalidDataException>(
            () => RadpackSerializer.Deserialize(payload, maxDecompressedBytes: 1024 * 1024)
        );
    }

    [TestMethod]
    public void ShortZstdRadpacks_AreRefused()
    {
        var payload = ZstdRadpack(10_000, 10_000);

        for (var length = 0; length < payload.Length; length++)
            Assert.ThrowsExactly<InvalidDataException>(
                () => RadpackSerializer.Deserialize(payload.AsSpan(0, length), 1024 * 1024)
            );
    }

    [TestMethod]
    public void Deserialize_RejectsUnknownTypeByteBeforeDecompressing()
    {
        var payload = new byte[] { (byte)'R', (byte)'A', (byte)'D', (byte)RadpackType.Max + 1 };

        Assert.ThrowsExactly<InvalidDataException>(() => RadpackSerializer.Deserialize(payload, maxDecompressedBytes: 1024));
    }
}
