using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass, DoNotParallelize]
public class FollowCameraTests
{
    [TestMethod]
    [DataRow(150f, 300f, 132f)]
    [DataRow(300f, 300f, 144f)]
    [DataRow(2323f, 300f, 144f)]
    [DataRow(-2323f, 300f, 144f)]
    [DataRow(100f, 0f, 120f)]
    [DataRow(float.NaN, 300f, 120f)]
    public void Follow_SmoothFovProducesValidProjection(float speed, float topSpeed, float expectedFov)
    {
        var oldFov = CameraSettings.Fov;
        var oldSmoothFov = CameraSettings.SmoothFov;

        try
        {
            CameraSettings.Fov = CameraPreset.MaxFov;
            CameraSettings.SmoothFov = true;
            var camera = new PerspectiveCamera { Fov = CameraSettings.Fov };
            var follow = new FollowCamera();
            var model = new Rad3d([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "follow-camera");
            var car = new BackendCar(model, 0, 0, 0, isClientPlayer: false);

            for (var tick = 0; tick < 160; tick++)
            {
                camera.OnBeforeGameTick();
                follow.Follow(camera, car, cxz: 0, lookback: 0, speed, topSpeed);
                camera.OnBeforeRender(1f);
                Assert.IsTrue(float.IsFinite(camera.ProjectionMatrix.M11) && camera.ProjectionMatrix.M11 > 0);
            }

            Assert.AreEqual(expectedFov, camera.Fov, 0.001f);
        }
        finally
        {
            CameraSettings.Fov = oldFov;
            CameraSettings.SmoothFov = oldSmoothFov;
        }
    }
}
