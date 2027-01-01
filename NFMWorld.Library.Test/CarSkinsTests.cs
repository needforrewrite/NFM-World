using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class CarSkinsTests
{
    [TestInitialize]
    public void MountData() => TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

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
    public void Combine_UsesAllSkinWheelsWithoutChangingPhysics()
    {
        var source = RadParser.ParseRad(
            "w(-39,2,72,11,17,20)\nw(39,2,72,11,-17,20)\nw(-39,2,-84,0,21,25)\nw(39,2,-84,0,-21,25)\n"
        );
        var art = RadParser.ParseRad(
            "w(-50,8,90,11,24,30)\nw(50,8,90,11,-24,30)\nw(-50,8,-95,0,24,30)\nw(50,8,-95,0,-24,30)\nw(60,8,-95,0,-24,30)\n"
        );
        var skinned = CarPaint.CreateInstance(CarSkins.Combine(source, art));
        var stockCar = new BackendCar(source, 0, 0, 0, true);
        var skinCar = new BackendCar(skinned, 0, 0, 0, true);

        CollectionAssert.AreEqual(source.Wheels, skinned.Wheels);
        CollectionAssert.AreEqual(art.Wheels, skinned.RenderWheels);
        CollectionAssert.AreEqual(stockCar.CollisionWheels.ToArray(), skinCar.CollisionWheels.ToArray());
        Assert.AreEqual(stockCar.GroundAt, skinCar.GroundAt);
        Assert.AreEqual(GameplayIdentity.Model(source), GameplayIdentity.Model(skinned));

        CarWheels.Apply(skinned, new WheelAppearance { OriginalWheels = true });
        CollectionAssert.AreEqual(art.Wheels, skinned.RenderWheels);
        CollectionAssert.AreEqual(source.Wheels, skinned.Wheels);
    }

    [TestMethod]
    [DataRow(30, 2, -13)]
    [DataRow(10, 2, 13)]
    [DataRow(20, 2, 0)]
    [DataRow(20, 12, -10)]
    public void GroundOffset_AlignsSkinWheelBottomsWithoutMovingPhysics(int height, int y, int expected)
    {
        const string wheels = "w(-39,2,72,11,17,20)\nw(39,2,72,11,-17,20)\nw(-39,2,-84,0,17,20)\nw(39,2,-84,0,-17,20)\n";
        var stock = RadParser.ParseRad(wheels);
        var art = RadParser.ParseRad(wheels.Replace(",2,", $",{y},").Replace(",20)", $",{height})"));
        var car = new BackendCar(CarPaint.CreateInstance(CarSkins.Combine(stock, art)), 0, 0, 0, true);
        var position = car.Position;
        var key = GameplayIdentity.Model(car.Rad);

        var offset = CarSkins.GroundOffset(car);

        Assert.AreEqual(expected, offset);
        foreach (var wheel in car.Rad.RenderWheels)
            Assert.AreEqual(car.GroundAt, wheel.Ground + offset);
        Assert.AreEqual(position, car.Position);
        Assert.AreEqual(key, GameplayIdentity.Model(car.Rad));
        CollectionAssert.AreEqual(stock.Wheels, car.CollisionWheels.ToArray());
        Assert.AreEqual(0, CarSkins.GroundOffset(new BackendCar(stock, 0, 0, 0, true)));
    }

    [TestMethod]
    public void GroundOffset_UsesTheLowestSkinWheelIncludingExtraWheels()
    {
        var stock = RadParser.ParseRad(
            "w(-39,2,72,11,17,20)\nw(39,2,72,11,-17,20)\nw(-39,2,-84,0,17,20)\nw(39,2,-84,0,-17,20)\n"
        );
        var art = RadParser.ParseRad(
            "w(-39,2,72,11,17,10)\nw(39,2,72,11,-17,10)\nw(-39,2,-84,0,17,10)\nw(39,2,-84,0,-17,10)\nw(45,2,-84,0,-17,40)\n"
        );
        var car = new BackendCar(CarSkins.Combine(stock, art), 0, 0, 0, true);

        Assert.AreEqual(-26, CarSkins.GroundOffset(car));
        Assert.AreEqual(car.GroundAt, art.Wheels[4].Ground + CarSkins.GroundOffset(car));
    }

    [TestMethod]
    public void EveryShippedSkin_LoadsOnItsCar()
    {
        Color3?[] colors =
        [
            new(200, 40, 60), new(40, 200, 60), new(40, 60, 200), new(200, 180, 60)
        ];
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
                var art = RadParser.ParseRad(System.Text.Encoding.UTF8.GetString(CarSkins.ReadSource(id, name)!), id);
                CollectionAssert.AreEqual(art.Wheels, skinned.RenderWheels, $"{id}: {name}");
                CollectionAssert.AreEqual(car.Wheels, skinned.Wheels, $"{id}: {name}");

                var slots = CarPaint.Slots(skinned).Select(slot => slot.Slot).ToArray();
                Assert.Contains(0, slots, $"{id}: {name}");
                var painted = CarPaint.CreateInstance(skinned, colors);
                foreach (var poly in painted.Polys)
                    if (poly.ColNum is { } slot)
                        Assert.AreEqual(colors[slot]!.Value, poly.Color, $"{id}: {name}, slot {slot}");
                checkedSkins++;
            }
        }

        Assert.IsTrue(checkedSkins >= 10, $"found only {checkedSkins} skins");
    }

    [TestMethod]
    [DoNotParallelize]
    public void Dress_KeepsTheSkinsColoursWhereTheRecordedCarIsUnpainted()
    {
        const string id = "nfmm/king";
        var stock = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/king.rad"), id);
        var skin = CarPaint.Slots(CarSkins.Resolve(stock, "NFM 1"));
        var chosen = new Color3(200, 30, 40);
        var hadPrevious = BackendGameSparker.dynamic_models.TryGetValue(id, out var previous);
        BackendGameSparker.dynamic_models[id] = (0, stock);

        try
        {
            var dressed = CarPaint.Slots(
                CarSkins.Dress(CarPaint.CreateInstance(stock, [chosen]), new CarCosmetics { Skin = "NFM 1" })
            );

            Assert.AreEqual(chosen, dressed[0].Color);
            Assert.AreEqual(skin[1], dressed[1]);
        }
        finally
        {
            if (hadPrevious)
                BackendGameSparker.dynamic_models[id] = previous;
            else
                BackendGameSparker.dynamic_models.Remove(id);
        }
    }

    private static Rad3d Triangle(float size)
        => RadParser.ParseRad($"<p>\nc(10,10,10)\np({size},0,0)\np(0,{size / 2},0)\np(0,0,{size / 2})\n</p>\n");
}
