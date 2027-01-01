using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class CarSkinsTests
{
    [TestMethod]
    public void ParseDeclarations_RejectsPathsOutsideTheModelsFolder()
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

    [TestMethod]
    public void EveryShippedSkin_LoadsOnItsCar()
    {
        var checkedSkins = 0;

        foreach (var path in TheVFS.VFS.EnumerateFiles("data/models/nfmm/cars", "*.rad"))
        {
            var id = "nfmm/" + path[(path.LastIndexOf('/') + 1)..^".rad".Length];
            var car = RadParser.ParseRad(TheVFS.VFS.ReadAllText(path), id);

            foreach (var name in CarSkins.Names(id))
            {
                var skinned = CarSkins.Resolve(car, name);
                Assert.AreNotSame(car, skinned, $"{id}: {name}");
                Assert.AreNotEqual(0, skinned.Polys.Length);
                Assert.AreEqual(car.MaxRadius, skinned.MaxRadius);
                checkedSkins++;
            }
        }

        Assert.IsTrue(checkedSkins >= 10, $"found only {checkedSkins} skins");
    }

    private static Rad3d Triangle(float size)
        => RadParser.ParseRad($"<p>\nc(10,10,10)\np({size},0,0)\np(0,{size / 2},0)\np(0,0,{size / 2})\n</p>\n");
}
