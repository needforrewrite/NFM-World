using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass, DoNotParallelize]
public class WheelSwapTests
{
    private const string Wheels = """
                                  w(-39,2,72,11,17,20)
                                  w(39,2,72,11,-17,20)
                                  w(-39,2,-84,0,21,25)
                                  w(39,2,-84,0,-21,25)
                                  """;

    [TestMethod]
    public void Swap_KeepsPhysicsFieldsRadiusAndGameplayKey()
    {
        var rad = RadParser.ParseRad(Wheels);
        var stock = rad.Wheels.ToArray();
        var radius = rad.MaxRadius;
        var key = GameplayIdentity.Model(rad);

        WheelSwap.Apply(rad, Publish(Disc()));

        Assert.AreEqual(radius, rad.MaxRadius);
        Assert.AreEqual(key, GameplayIdentity.Model(rad));

        for (var i = 0; i < stock.Length; i++)
        {
            var wheel = rad.Wheels[i];
            Assert.IsNotNull(wheel.Polys);
            Assert.AreEqual(stock[i].Position, wheel.Position);
            Assert.AreEqual(stock[i].Rotates, wheel.Rotates);
            Assert.AreEqual(stock[i].Width, wheel.Width);
            Assert.AreEqual(stock[i].Height, wheel.Height);
        }
    }

    [TestMethod]
    public void Swap_FitsEachWheelSizeAndMirrorsBySide()
    {
        var rad = RadParser.ParseRad(Wheels);

        WheelSwap.Apply(rad, Publish(Disc()));

        foreach (var wheel in rad.Wheels)
        {
            var (min, max) = Bounds(wheel);
            var half = 0.4f * Math.Abs((float)wheel.Width);
            var radius = 1.3f * (float)wheel.Height;
            AssertNear(new Vector3(-half, -radius, -radius), min);
            AssertNear(new Vector3(half, radius, radius), max);

            // The source's marker point sits on its outer face, which must point away from the car.
            var marker = wheel.Polys![0].Points[0];
            Assert.AreEqual(Math.Sign((float)wheel.Position.X), Math.Sign(marker.X));
        }
    }

    [TestMethod]
    public void Swap_OnASkinFitsItsVisualWheelsAndRestoresThem()
    {
        var stock = RadParser.ParseRad(Wheels);
        var art = RadParser.ParseRad(Wheels.Replace(",17,20)", ",30,40)").Replace(",-17,20)", ",-30,40)"));
        var skinned = CarPaint.CreateInstance(CarSkins.Combine(stock, art));
        var key = GameplayIdentity.Model(skinned);
        WheelSwap.Apply(skinned, Publish(Disc()));

        for (var i = 0; i < art.Wheels.Length; i++)
        {
            var wheel = skinned.RenderWheels[i];
            var (min, max) = Bounds(wheel);
            var half = 0.4f * Math.Abs((float)art.Wheels[i].Width);
            var radius = 1.3f * (float)art.Wheels[i].Height;
            AssertNear(new Vector3(-half, -radius, -radius), min);
            AssertNear(new Vector3(half, radius, radius), max);
            Assert.AreEqual(art.Wheels[i].Position, wheel.Position);
        }

        Assert.AreEqual(key, GameplayIdentity.Model(skinned));
        CollectionAssert.AreEqual(stock.Wheels, skinned.Wheels);
        CarWheels.Apply(skinned, null);
        CollectionAssert.AreEqual(art.Wheels, skinned.RenderWheels);
    }

    [TestMethod]
    public void Swap_TurnsBodyPolygonsSoTheThinAxisIsTheAxle()
    {
        var rad = RadParser.ParseRad(Wheels);

        // Thin along Z, so the disc lies in the XY plane until it is turned.
        WheelSwap.Apply(rad, Publish(Disc(point => new Vector3(point.Z, point.Y, point.X))));

        var wheel = rad.Wheels[1];
        var (min, max) = Bounds(wheel);
        var half = 0.4f * Math.Abs((float)wheel.Width);
        var radius = 1.3f * (float)wheel.Height;
        AssertNear(new Vector3(-half, -radius, -radius), min);
        AssertNear(new Vector3(half, radius, radius), max);
    }

    [TestMethod]
    public void RemovingTheSwap_RestoresStockWheels()
    {
        var rad = RadParser.ParseRad(Wheels);
        var asset = Publish(Disc());
        var instance = CarPaint.CreateInstance(rad, wheelAsset: asset);
        Assert.IsNotNull(instance.Wheels[0].Polys);
        Assert.IsNull(rad.Wheels[0].Polys);

        CarWheels.Apply(instance, null);
        WheelSwap.Apply(instance, null);

        CollectionAssert.AreEqual(rad.Wheels, instance.Wheels);
    }

    [TestMethod]
    public void MissingAsset_LeavesStockWheels()
    {
        var rad = RadParser.ParseRad(Wheels);
        var stock = rad.Wheels.ToArray();

        WheelSwap.Apply(rad, "archive/" + new string('0', 64));

        CollectionAssert.AreEqual(stock, rad.Wheels);
    }

    /// <summary>A lopsided disc, thin along X, with its first point on the +X face.</summary>
    private static Rad3dPoly[] Disc(Func<Vector3, Vector3>? map = null)
    {
        Vector3[][] faces =
        [
            [new(9, 0, 7), new(9, 7, 0), new(9, 0, -7)],
            [new(5, -7, 0), new(5, 0, 7), new(5, 0, -7)]
        ];

        return [.. faces.Select(face => new Rad3dPoly(
                new Color3(10, 20, 30),
                null,
                PolyType.Flat,
                LineType.Flat,
                0,
                map is null ? face : face.Select(map).ToArray(),
                [0, 1, 2]
            )
        )];
    }

    private static string Publish(Rad3dPoly[] polys)
    {
        ContentCache.MountAt(Path.Combine(Path.GetTempPath(), "nfmw-content-cache-tests"));
        var bytes = StockCatalog.PackageModel(AssetKind.Wheel, "test-wheel", new Rad3d(polys, false, "test-wheel"));
        var hash = ContentHashes.OfAsset(bytes);
        File.WriteAllBytes(Path.Combine(ContentCache.Root!, hash), bytes);

        return RadpackReader.ArchivePrefix + hash;
    }

    private static (Vector3 Min, Vector3 Max) Bounds(Rad3dWheelDef wheel)
    {
        var points = wheel.Polys!.SelectMany(poly => poly.Points).ToArray();

        return (points.Aggregate(Vector3.Min), points.Aggregate(Vector3.Max));
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
        => Assert.IsTrue(Vector3.Distance(expected, actual) < 0.01f, $"expected {expected}, got {actual}");
}
