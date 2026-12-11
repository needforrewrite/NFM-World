using FixedMathSharp;
using f64Vector3 = FixedMathSharp.Vector3d;
using NFMWorld.Interp;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;
using NFMWorldMath;

namespace NFMWorld.Library.Test;

[TestClass]
public class TransformTests
{
    [TestMethod]
    public void StationaryPoseAndDirectEditsMatchUncachedTransforms()
    {
        var transform = new TestTransform
        {
            PositionWithoutInterpolation = new f64Vector3(10, -20, 30),
            RotationWithoutInterpolation = Rotation(37, -22, 16)
        };
        Check(transform, 0);
        Check(transform, 0.75f);
        transform.Position = new f64Vector3(25, -5, 70);
        Check(transform, 0.25f);
        Check(transform, 0.9f);
        transform.GameTick();
        Check(transform, 0.5f);
        Check(transform, 0.8f);
        transform.PositionWithoutInterpolation = new f64Vector3(-100, 25, 30);
        transform.RotationWithoutInterpolation = Rotation(-85, 10, 4);
        Check(transform, 0.1f);
        Check(transform, 0.7f);
    }

    [TestMethod]
    [DataRow(170f, -170f)]
    [DataRow(-180f, 180f)]
    [DataRow(360f, 0f)]
    public void ChangingRotationStillInterpolatesEveryRender(float previous, float current)
    {
        var transform = new TestTransform { RotationWithoutInterpolation = Rotation(previous, 20, -8) };
        Check(transform, 0.8f);
        transform.Rotation = Rotation(current, -35, 75);
        Check(transform, 0);
        Check(transform, 0.25f);
        Check(transform, 0.75f);
        Check(transform, 1);
        transform.GameTick();
        Check(transform, 0.1f);
        Check(transform, 0.9f);
    }

    [TestMethod]
    public void StationaryChildTracksMovingParentsAndReparenting()
    {
        var parent = new TestTransform { PositionWithoutInterpolation = new f64Vector3(10, 0, 0) };
        var other = new TestTransform { PositionWithoutInterpolation = new f64Vector3(-15, 20, 40) };
        var child = new TestTransform { Parent = parent, PositionWithoutInterpolation = new f64Vector3(0, -5, 30) };
        Check(parent, 0.5f);
        Check(other, 0.5f);
        Check(child, 0.5f);
        Check(child, 0.9f);
        parent.Position = new f64Vector3(50, -10, 0);
        parent.Rotation = Rotation(90, 15, -20);

        foreach (var alpha in new[] { 0.25f, 0.75f })
        {
            Check(parent, alpha);
            Check(child, alpha);
        }

        child.Parent = other;
        Check(child, 0.5f);
        child.Parent = null;
        Check(child, 0.5f);
        child.Parent = parent;
        Check(child, 0.5f);
    }

    private static void Check(TestTransform transform, float alpha)
    {
        var position = Interpolation.InterpolateCoord(
            (Vector3)transform.Position,
            (Vector3)transform.PreviousState.Position,
            alpha
        );
        var rotation = Interpolation.InterpolateEuler((Euler)transform.Rotation, (Euler)transform.PreviousState.Rotation, alpha);
        var expected = Matrix.CreateFromEuler(rotation) * Matrix.CreateTranslation(position);
        if (transform.Parent is { } parent)
            expected *= parent.MatrixWorld;
        transform.OnBeforeRender(alpha);
        foreach (var point in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            Assert.IsLessThan(
                0.0001f,
                Vector3.Distance(Vector3.Transform(point, expected), Vector3.Transform(point, transform.MatrixWorld))
            );
    }

    private static f64Euler Rotation(float yaw, float pitch, float roll)
        => new(
            f64AngleSingle.FromDegrees((Fixed64)yaw),
            f64AngleSingle.FromDegrees((Fixed64)pitch),
            f64AngleSingle.FromDegrees((Fixed64)roll)
        );

    private sealed class TestTransform : Transform
    {
        public override IReadOnlyList<ITransform> ChildTransforms => [];
    }
}
