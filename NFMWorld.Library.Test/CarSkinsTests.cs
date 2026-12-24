using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class CarSkinsTests
{
    [TestMethod]
    public void ParseDeclarations_RejectsPathsOutsideTheCarsFolder()
    {
        var skins = CarSkins.ParseDeclarations(
            """
            skin(Vintage,skins/2000tornados_vintage.rad)
            skin(Up,../secret.rad)
            skin(Root,/etc/passwd.rad)
            skin(Drive,c:/x.rad)
            skin(NoComma)
            skin(Broken,skins/a.rad
            """
        );

        CollectionAssert.AreEqual(new[] { ("Vintage", "skins/2000tornados_vintage.rad") }, skins);
    }

    [TestMethod]
    public void Combine_ChangesLooksButNotCollisionSize()
    {
        var source = Triangle(100);
        var skinned = CarSkins.Combine(source, Triangle(900));

        Assert.AreEqual(100, skinned.MaxRadius);
        Assert.AreEqual(900f, skinned.Polys[0].Points[0].X);
        Assert.AreSame(source.Stats.Name, skinned.Stats.Name);

        // A painted instance of a skin must keep the source's size too.
        Assert.AreEqual(100, CarPaint.CreateInstance(skinned).MaxRadius);
    }

    private static Rad3d Triangle(float size)
        => RadParser.ParseRad($"<p>\nc(10,10,10)\np({size},0,0)\np(0,{size / 2},0)\np(0,0,{size / 2})\n</p>\n");
}
