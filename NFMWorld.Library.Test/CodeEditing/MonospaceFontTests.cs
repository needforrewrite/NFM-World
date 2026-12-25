using System.IO.Compression;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class MonospaceFontTests
{
    [TestMethod]
    public void RobotoMono_EveryBakedGlyph_IsOutsideAtItsCorners()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "nfm-world.slnx")))
            directory = directory.Parent;

        using var file = File.OpenRead(Path.Combine(directory!.FullName, "nfm-world/data/fonts/RobotoMono-Regular.msdf"));
        // magic, format, font hash, payload hash
        file.Position = 4 + 4 + 8 + 4;
        using var reader = new BinaryReader(new DeflateStream(file, CompressionMode.Decompress));

        var count = reader.ReadInt32();
        Assert.IsTrue(count > 0);
        var inverted = new List<int>();

        for (var i = 0; i < count; i++)
        {
            var glyph = reader.ReadInt32();
            // advance, bearing, four bounds, em size, range
            reader.ReadBytes(4 * 2 + 4 * 8 + 4 * 2);
            var width = reader.ReadInt32();
            var height = reader.ReadInt32();
            var rgba = reader.ReadBytes(reader.ReadInt32());

            if (rgba.Length == 0)
                continue;

            int[] corners = [0, width - 1, (height - 1) * width, height * width - 1];
            if (corners.Any(texel => rgba[texel * 4 + 3] >= 128))
                inverted.Add(glyph);
        }

        Assert.AreEqual(0, inverted.Count, "inverted glyphs: " + string.Join(",", inverted));
    }
}
