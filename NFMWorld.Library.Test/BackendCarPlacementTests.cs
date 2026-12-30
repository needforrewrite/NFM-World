using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using fix64 = FixedMathSharp.Fixed64;
using f64Vector3 = FixedMathSharp.Vector3d;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
public class BackendCarPlacementTests
{
    [TestMethod]
    public void KeepAt_CountsAPlacementOnlyWhenTheCarMoves()
    {
        var rad = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "nfmm/test");
        var car = new BackendCar(rad, 0, 0, 0, isClientPlayer: true);
        var start = new StartTransform(new f64Vector3(100, 250, 200), f64Euler.Identity);

        car.KeepAt(start);
        var placed = car.PlacementRevision;
        car.KeepAt(start);
        Assert.AreEqual(placed, car.PlacementRevision);

        car.KeepAt(start with { Position = new f64Vector3(150, 250, 200) });
        Assert.AreEqual(placed + 1, car.PlacementRevision);
        Assert.AreEqual((fix64)150, car.Position.X);
    }
}
