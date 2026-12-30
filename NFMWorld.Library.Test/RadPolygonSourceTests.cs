using System.Numerics;
using NFMWorld.UI;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class RadPolygonSourceTests
{
    private const string Source = """
                                  // body
                                  <p>
                                  c(10,20,30)
                                  p(0,0,0)
                                  p(100,0,0)
                                  p(0,0,50)
                                  </p>
                                  <wheel>
                                  <p>
                                  c(1,2,3)
                                  p(0,0,0)
                                  p(5,0,0)
                                  p(0,5,0)
                                  </p>
                                  </wheel>
                                  [p]
                                  p(7,0,0)
                                  p(107,0,0)
                                  p(7,0,50)
                                  [/p]
                                  <p>
                                  c(40,50,60)
                                  p(9,0,0)
                                  p(109,0,0)
                                  p(9,0,50)
                                  </p>
                                  """;

    private static Rad3dPoly[] Parse(string text) => RadParser.ParseRad(text, "test").Polys;

    [TestMethod]
    [DataRow("\n")]
    [DataRow("\r\n")]
    public void DeletingAPolygonKeepsTheOthersAsTheyWere(string newline)
    {
        var text = Source.ReplaceLineEndings(newline);
        var before = Parse(text);
        var edited = RadPolygonSource.Delete(text, new HashSet<int> { 0 });
        var after = Parse(edited);

        Assert.HasCount(before.Length - 1, after);

        for (var i = 0; i < after.Length; i++)
        {
            CollectionAssert.AreEqual(before[i + 1].Points, after[i].Points);
            Assert.AreEqual(before[i + 1].Color, after[i].Color);
        }

        StringAssert.Contains(edited, "// body");
        Assert.AreEqual(edited, edited.ReplaceLineEndings(newline));
    }

    [TestMethod]
    public void MirrorAddsCopiesBehindTheSelection()
    {
        var before = Parse(Source);
        var (text, first, count) = RadPolygonSource.Mirror(Source.ReplaceLineEndings("\n"), new HashSet<int> { 0, 1 }, 0);
        var after = Parse(text);

        Assert.AreEqual((2, 2), (first, count));
        Assert.HasCount(before.Length + 2, after);

        for (var i = 0; i < 2; i++)
        {
            CollectionAssert.AreEqual(
                before[i].Points.Select(point => point with { X = -point.X }).ToArray(),
                after[first + i].Points
            );
            Assert.AreEqual(before[i].Color, after[first + i].Color);
        }

        Assert.AreEqual(before[^1].Color, after[^1].Color);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void MirroredDecalStaysOnTheOuterSide(int axis)
    {
        const string source = "<p>\nc(1,1,1)\ndecal(2)\np(10,40,0)\np(90,70,5)\np(20,10,60)\n</p>\n";
        var after = Parse(RadPolygonSource.Mirror(source, new HashSet<int> { 0 }, axis).Text);
        var flip = Vector3.One;
        flip[axis] = -1;

        var original = after[0].Normal * after[0].DecalOffset * flip;
        var copy = after[1].Normal * after[1].DecalOffset;
        Assert.IsLessThan(0.001f, Vector3.Distance(original, copy));
    }

    [TestMethod]
    public void RecolorLeavesAPolygonThatInheritedTheColorAlone()
    {
        const string source = "<p>\nc(10,20,30)\np(0,0,0)\np(9,0,0)\np(0,0,9)\n</p>\n[p]\np(1,0,0)\np(9,0,0)\np(0,0,9)\n[/p]\n";
        var after = Parse(RadPolygonSource.Recolor(source, new HashSet<int> { 0 }, new Color3(200, 0, 0)));

        Assert.AreEqual(new Color3(200, 0, 0), after[0].Color);
        Assert.AreEqual(new Color3(10, 20, 30), after[1].Color);
    }

    [TestMethod]
    [DataRow("\n")]
    [DataRow("\r\n")]
    public void AttachmentEditsReachTheOneTheParserCounts(string newline)
    {
        var text = "atline(z,60) // side\n<p>\nc(1,1,1)\np(0,0,0)\np(9,0,0)\np(0,0,9)\n</p>\n  atp(0,2800)\natp(0,-2800)"
            .ReplaceLineEndings(newline);

        text = RadPolygonSource.SetAttachment(text, 1, new RadAttachment(null, 12.5f, -40));
        text = RadPolygonSource.SetAttachment(text, 2, new RadAttachment(AttachmentLineDirection.Z, -7, 0));
        text = RadPolygonSource.AddAttachment(text, new RadAttachment(AttachmentLineDirection.X, 0, 0.25f));
        text = RadPolygonSource.AddAttachment(text, new RadAttachment(null, 3, 4));
        text = RadPolygonSource.DeleteAttachment(text, 0);

        Assert.AreEqual(
            "atline(z,-7) // side\n<p>\nc(1,1,1)\np(0,0,0)\np(9,0,0)\np(0,0,9)\n</p>\natp(12.5,-40)\natline(x,0.25)\natp(3,4)"
                .ReplaceLineEndings(newline),
            text
        );

        var model = RadParser.ParseRad(text, "test");
        Assert.AreEqual(4, RadAttachment.Count(model));
        Assert.AreEqual(new RadAttachment(null, 12.5f, -40), RadAttachment.Get(model, 0));
        Assert.AreEqual(new RadAttachment(null, 3, 4), RadAttachment.Get(model, 1));
        Assert.AreEqual(new RadAttachment(AttachmentLineDirection.Z, -7, 0), RadAttachment.Get(model, 2));
        Assert.AreEqual(new RadAttachment(AttachmentLineDirection.X, 0, 0.25f), RadAttachment.Get(model, 3));
        Assert.IsNull(RadAttachment.Get(model, 4));
    }

    [TestMethod]
    public void TheFirstAttachmentGoesToTheEndOfTheFile()
        => Assert.AreEqual(
            "// piece\natp(0,-0.5)\n",
            RadPolygonSource.AddAttachment("// piece", new RadAttachment(null, -0f, -0.5f))
        );

    [TestMethod]
    public void TrackValuesAreReplacedOrInsertedInTheirOwnBox()
    {
        const string source = "<track>\r\nradx(5)\r\ntx(1)\r\n</track>\r\n<track>\r\nradx(10) // wide\r\ntx(20)\r\n</track>\r\n";
        var edited = RadPolygonSource.SetTrackValues(source, 1, new Dictionary<string, int> { ["radx"] = 30, ["ty"] = -4 });

        Assert.AreEqual(
            "<track>\r\nradx(5)\r\ntx(1)\r\n</track>\r\n<track>\r\nradx(30) // wide\r\ntx(20)\r\nty(-4)\r\n</track>\r\n",
            edited
        );
        Assert.AreEqual(30, RadPolygonSource.TrackValue(edited, 1, "radx"));
        Assert.AreEqual(0, RadPolygonSource.TrackValue(edited, 1, "tz"));
    }
}
