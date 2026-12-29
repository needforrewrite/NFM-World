using FixedMathSharp;
using NFMWorldLibrary.Backend;

namespace NFMWorldLibrary.Navigation;

// What baked navigation caches need from the driver. The rest of NavigationDriver is outside
// NavigationFingerprintSource in NFMWorld.Library.csproj, so StageNavigation, NavigationProbe and
// AircheckBank must not use it.
public sealed partial class NavigationDriver
{
    public readonly record struct LaunchCandidate(
        (fix64 X, fix64 Y, fix64 Z) Lip,
        (fix64 X, fix64 Y, fix64 Z) Point,
        fix64 DX,
        fix64 DZ,
        int OwnerIndex,
        int LandingOwnerIndex);

    internal static double HeadingDeg(BackendCar car)
    {
        var nose = car.CarPhysics.NoseDirection;
        var nx = (double)nose.X;
        var nz = (double)nose.Z;

        if (Math.Max(nx * nx + nz * nz, 0.0025) != 0.0025)
        {
            var a = Math.Atan2(nz, nx) * 180 / Math.PI - 90;

            return a - 360 * Math.Round(a / 360);
        }

        var d = (double)car.Rotation.Xz.Degrees % 360;
        if (d > 180)
            d -= 360;
        if (d < -180)
            d += 360;

        return d;
    }

    // A successful landing on another road does not make it an approach to this gate.
    internal static bool ServesGate(BackendStage stage, LaunchCandidate ramp, int gateIndex)
    {
        var gate = stage.Checkpoints[gateIndex];

        if (fix64.Abs(ramp.Point.Y - gate.Position.Y) > 2000)
            return false;
        var bounds = gate.OriginalPlacement.CustomTriggerBounds ?? StageTriggerBounds.CheckpointDefault;
        var dx = (double)(gate.Position.X - ramp.Lip.X);
        var dz = (double)(gate.Position.Z - ramp.Lip.Z);
        var along = dx * (double)ramp.DX + dz * (double)ramp.DZ;
        var lateral = dx * (double)ramp.DZ - dz * (double)ramp.DX;

        return along > 0
               && Math.Abs(lateral) <= bounds.Width * 0.5
               && (ramp.Point.Y < ramp.Lip.Y || ramp.Point.Y <= gate.Position.Y + (fix64)bounds.HalfSize.Y);
    }
}
