using NFMWorld.PluginSystem;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Util;

namespace NFMWorldLibrary.Helpers;

[PluginVisible]
public class FixHoopHelper
{
    [PluginVisible]
    public static bool HandleFixHoops(BackendStage currentStage, BackendCar car)
    {
        if (car.HasLeftRace || FindFixHoop(currentStage, car.Position) < 0)
            return false;
        car.Fix();

        return true;
    }

    [PluginVisible]
    public static int FindFixHoop(BackendStage stage, f64Vector3 position)
    {
        for (var i = 0; i < stage.FixHoops.Count; i++)

            if (IsInRange(stage.FixHoops[i], position, StageTriggerBounds.FixHalfDepth))
                return i;

        return -1;
    }

    [PluginVisible]
    public static bool IsInRange(StageObject hoop, f64Vector3 position, int depth)
    {
        if (!hoop.IsFixHoopActive)
            return false;

        // The hoop faces along its own Z; axis-aligned tests only matched an unrotated hoop.
        var inverseRotation = Matrix.Transpose(Matrix.CreateFromEuler((Euler)hoop.Rotation));
        var local = Vector3.TransformNormal((Vector3)(position - hoop.Position), inverseRotation);

        if (hoop.OriginalPlacement.CustomTriggerBounds is { } bounds)
        {
            var halfSize = bounds.HalfSize;
            local -= bounds.Offset;
            // Preserve the extra reach used to validate delayed multiplayer positions.
            var depthPadding = depth - StageTriggerBounds.FixHalfDepth;
            var x = local.X / halfSize.X;
            var y = local.Y / halfSize.Y;

            return MathF.Abs(local.Z) < halfSize.Z + depthPadding && x * x + y * y < 1f;
        }

        return fix64.Abs((fix64)local.Z) < depth
               && UMath.Py(local.X / 100f, 0f, local.Y / 100f, 0f) < StageTriggerBounds.FixRadiusSquared;
    }
}
