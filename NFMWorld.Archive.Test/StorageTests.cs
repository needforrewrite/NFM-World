using System.Net;
using NFMWorld.Archive;

namespace NFMWorld.Archive.Test;

[TestClass]
public class FileStorageTests
{
    private string _root = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "nfmw-storage-test", Guid.NewGuid().ToString("N"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [TestMethod]
    public async Task Put_NamesTheFileByItsOwnHash()
    {
        var storage = new FileStorage(_root);
        var bytes = "hello radpack"u8.ToArray();

        var (hash, relative, size) = await storage.PutAsync((ReadOnlyMemory<byte>)bytes, CancellationToken.None);

        Assert.AreEqual(bytes.Length, (int)size);
        Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), hash);
        Assert.AreEqual($"{hash[..2]}/{hash}", relative);
        Assert.IsTrue(storage.Exists(relative));
    }

    private static byte[] Radpack(int level)
    {
        var body = Enumerable.Range(0, 200_000).Select(i => (byte)(i * i / 700)).ToArray();
        var target = new byte[System.IO.Compression.ZstandardEncoder.GetMaxCompressedLength(body.Length)];
        Assert.IsTrue(System.IO.Compression.ZstandardEncoder.TryCompress(body, target, out var written, level, 0));

        return [.. "RAD"u8, 0x81, .. BitConverter.GetBytes(body.Length), .. target.AsSpan(0, written)];
    }

    [TestMethod]
    public async Task Put_TheSameRadpackCompressedDifferentlyYieldsOneFileAndItsSize()
    {
        var storage = new FileStorage(_root);
        var first = Radpack(1);
        var second = Radpack(19);
        Assert.AreNotEqual(first.Length, second.Length);

        var stored = await storage.PutAsync((ReadOnlyMemory<byte>)first, CancellationToken.None);
        var again = await storage.PutAsync((ReadOnlyMemory<byte>)second, CancellationToken.None);

        Assert.AreEqual(NFMWorldLibrary.Content.ContentHashes.OfAsset(first), stored.Hash);
        Assert.AreEqual(stored, again);
        Assert.AreEqual(first.Length, (int)again.Size);
    }

    [TestMethod]
    public async Task Put_ADamagedRadpackNeverTakesTheNameOfTheIntactOne()
    {
        var storage = new FileStorage(_root);
        var intact = Radpack(3);
        var longer = intact.ToArray();
        longer[4]++;
        var shorter = intact.ToArray();
        shorter[4]--;

        foreach (var damaged in new[] { intact[..^9], intact[..8], longer, shorter })
        {
            var (hash, _, _) = await storage.PutAsync((ReadOnlyMemory<byte>)damaged, CancellationToken.None);
            Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(damaged)), hash);
        }
    }

    [TestMethod]
    public async Task Put_TwiceWithTheSameBytesYieldsOneFile()
    {
        var storage = new FileStorage(_root);
        var bytes = "same"u8.ToArray();

        var (hash1, path1, _) = await storage.PutAsync((ReadOnlyMemory<byte>)bytes, CancellationToken.None);
        var (hash2, path2, _) = await storage.PutAsync((ReadOnlyMemory<byte>)bytes, CancellationToken.None);

        Assert.AreEqual(hash1, hash2);
        Assert.AreEqual(path1, path2);
        Assert.IsEmpty(Directory.GetFiles(Path.Combine(_root, "incoming")));
    }

    [TestMethod]
    public async Task Put_RefusesAnOversizedStream()
    {
        var storage = new FileStorage(_root);
        using var stream = new MemoryStream(new byte[2048]);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => storage.PutAsync(
                stream,
                maxBytes: 1024,
                CancellationToken.None
            )
        );
    }

    [TestMethod]
    public void OpenRead_RefusesAPathThatEscapesTheRoot()
    {
        var storage = new FileStorage(_root);

        Assert.ThrowsExactly<InvalidOperationException>(() => storage.OpenRead("../../etc/passwd"));
    }
}
