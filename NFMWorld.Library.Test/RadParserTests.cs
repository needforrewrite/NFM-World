using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class RadParserTests
{
    [TestMethod]
    public void MissingPolygonColors_InheritLastDefinedRgbAndPaintSlot()
    {
        const string triangle = "p(0,0,0)\np(40,0,0)\np(0,0,40)";
        var model = RadParser.ParseRad(
            $"""
             1stColor(51,51,51)
             <p>
             {triangle}
             </p>
             <p>
             c(51,51,51)
             glass
             {triangle}
             </p>
             <p>
             gr(-30)
             fs(-1)
             {triangle}
             </p>
             [p]
             {triangle}
             [/p]
             <p>
             c(g)
             {triangle}
             </p>
             <p>
             {triangle}
             </p>
             <p>
             c(0,0,0)
             {triangle}
             </p>
             <p>
             {triangle}
             </p>
             """
        );

        Assert.HasCount(8, model.Polys);
        Assert.AreEqual(new Color3(), model.Polys[0].Color);
        Assert.IsNull(model.Polys[0].ColNum);
        Assert.AreEqual(PolyType.Glass, model.Polys[1].PolyType);

        for (var i = 1; i <= 3; i++)
        {
            Assert.AreEqual(new Color3(51, 51, 51), model.Polys[i].Color);
            Assert.AreEqual<int?>(0, model.Polys[i].ColNum);
        }

        Assert.AreEqual(PolyType.Flat, model.Polys[2].PolyType);
        Assert.AreEqual(PolyType.CGround, model.Polys[4].PolyType);
        Assert.IsNull(model.Polys[4].ColNum);
        Assert.AreEqual(new Color3(51, 51, 51), model.Polys[5].Color);
        Assert.AreEqual<int?>(0, model.Polys[5].ColNum);

        for (var i = 6; i <= 7; i++)
        {
            Assert.AreEqual(new Color3(), model.Polys[i].Color);
            Assert.IsNull(model.Polys[i].ColNum);
        }
    }
}
