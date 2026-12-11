using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Helpers;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using f64AngleSingle = NFMWorldLibrary.FixedMath.f64AngleSingle;
using f64Euler = NFMWorldLibrary.FixedMath.f64Euler;
using f64Vector3 = FixedMathSharp.Vector3d;

namespace NFMWorld.Library.Test;

[TestClass]
public class FixHoopTriggerTests
{
    [TestMethod]
    public void EditedHoopUsesRotatedEllipticalBoundsAndServerDepthPadding()
    {
        var rotation = Yaw(45);
        var hoop = CreateHoop(rotation);
        hoop.OriginalPlacement = hoop.OriginalPlacement with
        {
            TriggerBounds = new StageTriggerBounds(1600, 400, 800, OffsetX: 300, OffsetZ: 200)
        };

        Assert.IsTrue(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 1000, 590), 200));
        Assert.IsFalse(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 1101, 590), 200));
        Assert.IsFalse(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 1000, 601), 200));
        Assert.IsTrue(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 1000, 601), 1500));
        Assert.IsFalse(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 1000, 1901), 1500));
    }

    [TestMethod]
    public void RotatedHoop_TriggersAcrossItsOwnAperture()
    {
        var rotation = Yaw(45);
        var hoop = CreateHoop(rotation);

        Assert.IsTrue(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 500, 150), 200));
        Assert.IsFalse(FixHoopHelper.IsInRange(hoop, OnHoop(rotation, 500, 250), 200));
    }

    [TestMethod]
    public void UnrotatedHoop_KeepsItsOriginalRange()
    {
        var hoop = CreateHoop(f64Euler.Identity);

        Assert.IsTrue(FixHoopHelper.IsInRange(hoop, new f64Vector3(400, 0, 150), 200));
        Assert.IsFalse(FixHoopHelper.IsInRange(hoop, new f64Vector3(400, 0, 250), 200));
    }

    [TestMethod]
    public void NinetyDegreeHoop_TriggersAlongItsRotatedAxis()
    {
        var hoop = CreateHoop(Yaw(90));

        Assert.IsTrue(FixHoopHelper.IsInRange(hoop, new f64Vector3(150, 0, 400), 200));
        Assert.IsFalse(FixHoopHelper.IsInRange(hoop, new f64Vector3(250, 0, 400), 200));
    }

    private static f64Euler Yaw(int degrees)
        => new f64Euler(f64AngleSingle.FromDegrees(degrees), f64AngleSingle.ZeroAngle, f64AngleSingle.ZeroAngle);

    private static StageObject CreateHoop(f64Euler rotation)
        => StageObject.CreateDefaultObject(
            new Rad3d([], CarStats.Default, [], null, [], [], false, [], "test/fixhoop"),
            f64Vector3.Zero,
            rotation,
            PiecePlacementType.FixHoop,
            AiNodeKind.FixHoop
        );

    /// <summary>A point in the hoop's placed frame (the stage rotation, not the mesh's spin).</summary>
    private static f64Vector3 OnHoop(f64Euler rotation, float across, float through)
        => (f64Vector3)Vector3.TransformNormal(new Vector3(across, 0, through), Matrix.CreateFromEuler((Euler)rotation));
}
