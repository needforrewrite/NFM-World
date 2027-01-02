using System.Numerics;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Rendering;
using NFMWorldLibrary.Util;
using NFMWorldMath;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class WheelAlignmentTests
{
    [TestMethod]
    public void LegacyWheels_DefaultToZeroAlignment()
    {
        var wheel = RadParser.ParseRad("w(-39,2,72,11,17,12)").Wheels[0];
        Assert.AreEqual(0f, wheel.Camber);
        Assert.AreEqual(0f, wheel.Toe);
    }

    [TestMethod]
    public void Alignment_IsPerWheelAndSurvivesSerializationAndAppearanceCopies()
    {
        var rad = RadParser.ParseRad("w(-39,2,72,11,17,12,-12.5,2.25)\nw(39,2,72,11,-17,12,12.5,-2.25)");
        var decoded = TightPackSerializer.Deserialize<Rad3d>(TightPackSerializer.Serialize(rad));
        var dressed = CarPaint.CreateInstance(rad, wheels: new WheelAppearance { OriginalWheels = true });

        for (var i = 0; i < 2; i++)
        {
            var sign = i == 0 ? -1 : 1;
            Assert.AreEqual(sign * 12.5f, rad.Wheels[i].Camber);
            Assert.AreEqual(sign * -2.25f, rad.Wheels[i].Toe);
            Assert.AreEqual(rad.Wheels[i].Camber, decoded.Wheels[i].Camber);
            Assert.AreEqual(rad.Wheels[i].Toe, decoded.Wheels[i].Toe);
            Assert.AreEqual(rad.Wheels[i].Camber, dressed.Wheels[i].Camber);
            Assert.AreEqual(rad.Wheels[i].Toe, dressed.Wheels[i].Toe);
        }
    }

    [TestMethod]
    public void CamberWithoutToe_DefaultsToeToZeroAndDoesNotChangeGameplayIdentity()
    {
        var plain = RadParser.ParseRad("w(-39,2,72,11,17,12)");
        var tilted = RadParser.ParseRad("w(-39,2,72,11,17,12,15.5)");
        Assert.AreEqual(15.5f, tilted.Wheels[0].Camber);
        Assert.AreEqual(0f, tilted.Wheels[0].Toe);
        tilted.Wheels[0] = tilted.Wheels[0] with { Toe = -3.25f };
        Assert.AreEqual(GameplayIdentity.Model(plain), GameplayIdentity.Model(tilted));
    }

    [TestMethod]
    [DataRow(0f, 0f, 0f)]
    [DataRow(0f, 0f, 35f)]
    [DataRow(-25f, 7.5f, 35f)]
    [DataRow(25f, -7.5f, -35f)]
    [DataRow(90f, 30f, 20f)]
    public void Spin_PreservesAlignedAxleAndTurnsAroundIt(float camber, float toe, float steering)
    {
        var pose = new Euler(AngleSingle.FromDegrees(steering), default, default);
        var aligned = WheelRotation.Create(pose, camber, toe);
        var axle = Vector3.TransformNormal(Vector3.UnitX, aligned);
        var radial = Vector3.TransformNormal(Vector3.UnitY, aligned);

        foreach (var spin in new[] { -180f, -90f, 45f, 90f, 180f, 360f })
        {
            pose.Pitch = AngleSingle.FromDegrees(spin);
            var rotated = WheelRotation.Create(pose, camber, toe);
            Near(axle, Vector3.TransformNormal(Vector3.UnitX, rotated));
            var actual = Vector3.TransformNormal(Vector3.UnitY, rotated);
            Near(Vector3.Transform(radial, Quaternion.CreateFromAxisAngle(axle, spin * MathF.PI / 180)), actual);
            Assert.AreEqual(0f, Vector3.Dot(axle, actual), 0.00001f);
        }
    }

    [TestMethod]
    public void ZeroAlignment_KeepsLegacyWheelRotation()
    {
        var rotation = new Euler(AngleSingle.FromDegrees(37), AngleSingle.FromDegrees(-83), default);
        var legacy = Matrix.CreateFromEuler(rotation);
        var wheel = WheelRotation.Create(rotation, 0, 0);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            Near(Vector3.TransformNormal(axis, legacy), Vector3.TransformNormal(axis, wheel));
    }

    [TestMethod]
    [DataRow("NaN,0")]
    [DataRow("0,Infinity")]
    public void NonFiniteAlignment_IsRejected(string angles)
        => Assert.ThrowsExactly<RadParseException>(() => RadParser.ParseRad($"w(-39,2,72,11,17,12,{angles})"));

    [TestMethod]
    public void Alignment_UsesSignedModelAxes()
    {
        var pose = new Euler();
        Near(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitX, WheelRotation.Create(pose, 90, 0)));
        Near(Vector3.UnitZ, Vector3.TransformNormal(Vector3.UnitX, WheelRotation.Create(pose, 0, 90)));
    }

    [TestMethod]
    public void InterpolatedSpin_UsesTheAlignedLocalAxle()
    {
        var wheel = new AlignedTransform();
        wheel.GameTick();
        wheel.Rotation = new NFMWorldLibrary.FixedMath.f64Euler(
            default,
            NFMWorldLibrary.FixedMath.f64AngleSingle.FromDegrees((FixedMathSharp.Fixed64)90),
            default
        );
        var aligned = WheelRotation.Create(default, 25, -12);
        var axle = Vector3.TransformNormal(Vector3.UnitX, aligned);
        var radial = Vector3.TransformNormal(Vector3.UnitY, aligned);

        foreach (var alpha in new[] { 0f, 0.5f, 1f })
        {
            wheel.OnBeforeRender(alpha);
            Near(axle, Vector3.TransformNormal(Vector3.UnitX, wheel.MatrixWorld));
            Near(
                Vector3.Transform(radial, Quaternion.CreateFromAxisAngle(axle, alpha * MathF.PI / 2)),
                Vector3.TransformNormal(Vector3.UnitY, wheel.MatrixWorld)
            );
        }
    }

    private sealed class AlignedTransform : Transform
    {
        public override IReadOnlyList<ITransform> ChildTransforms => [];
        protected override Matrix CreateRotationMatrix(Euler rotation) => WheelRotation.Create(rotation, 25, -12);
    }

    private static void Near(Vector3 expected, Vector3 actual)
        => Assert.IsLessThan(0.00001f, Vector3.Distance(expected, actual));
}
