using NFMWorld.PhysicsFS;

namespace NFMWorld.Library.Test;

[TestClass]
public class VirtualFSAsyncTests
{
    private static VirtualFS ScratchVfs(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "nfmw-vfs-test-" + Guid.NewGuid().ToString("N"));
        var vfs = new VirtualFS();
        vfs.MountWriteDestination(root);

        return vfs;
    }

    [TestMethod]
    public void MoveWriteFile_CreatesStageFolderAndRefusesOverwrite()
    {
        var vfs = ScratchVfs(out var root);
        const string source = "data/stages/user/se/dragrace.txt";
        const string target = "data/stages/user/rar1/dragrace.txt";

        try
        {
            vfs.WriteAllBytesAtomic(source, "name(Drag Race)"u8.ToArray());
            vfs.MoveWriteFile(source, target);
            Assert.IsFalse(vfs.FileExists(source));
            Assert.AreEqual("name(Drag Race)", vfs.ReadAllText(target));

            vfs.WriteAllBytesAtomic(source, "name(Other)"u8.ToArray());
            Assert.ThrowsExactly<IOException>(() => vfs.MoveWriteFile(source, target));
            Assert.AreEqual("name(Other)", vfs.ReadAllText(source));
            Assert.AreEqual("name(Drag Race)", vfs.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task WriteThenReadAllBytes_RoundTrips()
    {
        var vfs = ScratchVfs(out var root);

        try
        {
            var bytes = new byte[] { 1, 2, 3, 250 };
            await vfs.WriteAllBytesAtomicAsync("data/blob.bin", bytes);

            CollectionAssert.AreEqual(bytes, await vfs.ReadAllBytesAsync("data/blob.bin"));

            await vfs.WriteAllBytesAtomicAsync("data/blob.bin", new byte[] { 9 });

            CollectionAssert.AreEqual(new byte[] { 9 }, await vfs.ReadAllBytesAsync("data/blob.bin"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ReadAllTextAndLines_RoundTrip()
    {
        var vfs = ScratchVfs(out var root);

        try
        {
            await vfs.WriteAllBytesAtomicAsync("data/note.txt", "one\ntwo\nthree"u8.ToArray());

            Assert.AreEqual("one\ntwo\nthree", await vfs.ReadAllTextAsync("data/note.txt"));

            var lines = new List<string>();
            await foreach (var line in vfs.ReadAllLinesAsync("data/note.txt"))
                lines.Add(line);

            CollectionAssert.AreEqual(new[] { "one", "two", "three" }, lines);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ReadMissing_ThrowsFileNotFound()
    {
        var vfs = ScratchVfs(out var root);

        try
        {
            var threw = false;

            try
            {
                await vfs.ReadAllBytesAsync("data/absent.bin");
            }
            catch (FileNotFoundException)
            {
                threw = true;
            }

            Assert.IsTrue(threw);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ReadAllBytes_CancelledToken_Throws()
    {
        var vfs = ScratchVfs(out var root);

        try
        {
            await vfs.WriteAllBytesAtomicAsync("data/blob.bin", new byte[1024 * 1024]);

            var cancelled = false;

            try
            {
                await vfs.ReadAllBytesAsync("data/blob.bin", new CancellationToken(canceled: true));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            Assert.IsTrue(cancelled);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
