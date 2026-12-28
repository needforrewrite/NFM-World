using System.Numerics;
using FixedMathSharp;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class StageMirrorTests
{
    private static readonly Vector2 Origin = new(500, -300);

    [ClassInitialize]
    public static void Initialize(TestContext _) => StockStageParts.Load();

    [TestMethod]
    [DataRow("road", 0, 0)]
    [DataRow("road", 90, 0)]
    [DataRow("road", 45, 0)]
    [DataRow("road", 45, 20)]
    [DataRow("turn", 0, 0)]
    [DataRow("turn", 90, 0)]
    [DataRow("turn", 45, 0)]
    [DataRow("turn", 45, 20)]
    [DataRow("ramp30", 0, 0)]
    [DataRow("ramp30", 90, 0)]
    [DataRow("ramp30", 45, 0)]
    [DataRow("ramp30", 45, 20)]
    public void ReflectedPieceCoversTheReflectedGeometry(string part, int yaw, int pitch)
    {
        var rad = StockStageParts.Read(part);
        var piece = Piece(rad, new Vector3d(2000, 250, 1000), yaw, pitch);
        var match = StageMirror.Find(rad, []);

        foreach (var (x, z) in new[] { (true, false), (false, true), (true, true) })
        {
            var actual = World(StageMirror.Reflect(piece, x, z, Origin, match));

            foreach (var point in World(piece))
            {
                var expected = new Vector3(
                    x ? 2 * Origin.X - point.X : point.X,
                    point.Y,
                    z ? 2 * Origin.Y - point.Z : point.Z
                );
                var gap = actual.Min(candidate => Vector3.Distance(candidate, expected));
                Assert.IsLessThan(5f, gap, $"X={x} Z={z}: {expected} is {gap} away from the copy");
            }
        }
    }

    [TestMethod]
    public void SymmetricPieceOnTheMirrorLineCoincidesWithItsCopy()
    {
        var road = StockStageParts.Read("road");
        var match = StageMirror.Find(road, []);
        var onLine = Piece(road, new Vector3d(500, 250, 1000), 0, 0);
        var beside = onLine with { Position = new Vector3d(600, 250, 1000) };

        Assert.IsTrue(StageMirror.Coincides(onLine, StageMirror.Reflect(onLine, true, false, Origin, match)));
        Assert.IsFalse(StageMirror.Coincides(beside, StageMirror.Reflect(beside, true, false, Origin, match)));
    }

    [TestMethod]
    public void LeftAndRightPartsStandInForEachOther()
    {
        static Rad3d Part(string name, int side) => RadParser.ParseRad(
            $"<p>\nc(9,9,9)\np(0,0,0)\np({side * 400},0,0)\np({side * 400},0,900)\np({side * 100},-200,300)\n</p>",
            name
        );

        var left = Part("left", -1);
        var right = Part("right", 1);
        var match = StageMirror.Find(left, [left, right]);

        Assert.AreSame(right, match.Part);
        Assert.AreEqual(0, match.QuarterTurns);
    }

    private static PiecePlacement Piece(Rad3d rad, Vector3d position, int yaw, int pitch) => new(
        PiecePlacementType.CollisionObject,
        rad,
        position,
        new f64Euler(f64AngleSingle.FromDegrees(yaw), f64AngleSingle.FromDegrees(pitch), default)
    );

    private static Vector3[] World(PiecePlacement piece)
    {
        var matrix = Matrix4x4.CreateFromEuler((Euler)piece.Rotation) * Matrix4x4.CreateTranslation((Vector3)piece.Position);

        return piece.Object.Polys.SelectMany(poly => poly.Points).Distinct()
            .Select(point => Vector3.Transform(point, matrix)).ToArray();
    }
}
