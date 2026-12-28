using System.Numerics;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class WavefrontObjTests
{
    private static string Cube(int size) => $"""
                                             mtllib cube.mtl
                                             v 0 0 0
                                             v {size} 0 0
                                             v {size} {size} 0
                                             v 0 {size} 0
                                             v 0 0 {size}
                                             v {size} 0 {size}
                                             v {size} {size} {size}
                                             v 0 {size} {size}
                                             usemtl red
                                             f 1 2 3 4
                                             f 5/1 6/2 7/3 8/4
                                             f 1//1 2//1 6//1 5//1
                                             usemtl blue
                                             f -6/1/1 -7/1/1 -3/1/1 -2/1/1
                                             usemtl missing
                                             f 3 4 8 7
                                             f 1 4 8 5
                                             f 1 2 99
                                             """;

    private const string Materials = "newmtl red\nKd 1 0 0\nnewmtl blue\nKd 0 0 0.5\n";

    private static Rad3dPoly[] Import(string obj)
        => RadParser.ParseRad(WavefrontObj.Import(obj, file => file == "cube.mtl" ? Materials : null), "test").Polys;

    [TestMethod]
    public void CubeKeepsItsColorsAndTurnsUpright()
    {
        var polys = Import(Cube(100));

        Assert.HasCount(6, polys);
        CollectionAssert.AreEqual(
            new Vector3[] { new(0, 0, 0), new(100, 0, 0), new(100, -100, 0), new(0, -100, 0) },
            polys[0].Points
        );
        CollectionAssert.AreEqual(
            new Vector3[] { new(100, -100, 0), new(100, 0, 0), new(100, 0, -100), new(100, -100, -100) },
            polys[3].Points
        );
        Assert.AreEqual(new Color3(255, 0, 0), polys[2].Color);
        Assert.AreEqual(new Color3(0, 0, 128), polys[3].Color);
        Assert.AreEqual(new Color3(200, 200, 220), polys[4].Color);
    }

    [TestMethod]
    public void ExportedModelImportsUnchanged()
    {
        var polys = Import(Cube(100));
        var (obj, mtl) = WavefrontObj.Export(polys, "model.mtl");
        var read = RadParser.ParseRad(WavefrontObj.Import(obj, file => file == "model.mtl" ? mtl : null), "test").Polys;

        Assert.HasCount(polys.Length, read);

        for (var i = 0; i < read.Length; i++)
        {
            CollectionAssert.AreEqual(polys[i].Points, read[i].Points);
            Assert.AreEqual(polys[i].Color, read[i].Color);
        }
    }

    [TestMethod]
    public void TinyModelIsScaledToACarsSize()
    {
        var points = Import(Cube(2)).SelectMany(poly => poly.Points).ToArray();

        Assert.AreEqual(-150, points.Min(point => point.X));
        Assert.AreEqual(150, points.Max(point => point.X));
        Assert.AreEqual(-150, points.Min(point => point.Y));
        Assert.AreEqual(150, points.Max(point => point.Z));
    }

    [TestMethod]
    public void FileWithoutFacesIsRefused()
        => Assert.ThrowsExactly<InvalidDataException>(() => WavefrontObj.Import("v 0 0 0\nv 1 0 0\n", _ => null));
}
