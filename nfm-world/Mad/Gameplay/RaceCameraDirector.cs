using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld.Gameplay;

/// <summary>
/// Owns the race cameras and the active view mode, following the client car
/// each tick. Extracted from the race phase to keep it free of camera plumbing.
/// </summary>
public sealed class RaceCameraDirector
{
    public enum ViewMode
    {
        Follow,
        FollowStatic,
        Around,

        /// <summary>Stationary trackside camera that turns to watch the car pass.</summary>
        Watch,

        /// <summary>Free-flying camera, steered with the driving keys.</summary>
        Freelook
    }

    private readonly FollowCamera _playerFollowCamera = new();
    private readonly AroundCamera _playerAroundCamera = new();
    private readonly AroundStageCamera _stageAroundCamera = new();
    private readonly WatchCamera _watchCamera = new();
    private readonly FreelookCamera _freelookCamera = new();

    public ViewMode CurrentViewMode { get; private set; } = ViewMode.Follow;

    /// <summary>Navigation keys held, for <see cref="ViewMode.Freelook"/>.</summary>
    public FreelookInput Navigation { get; set; }

    public void CycleViewMode()
    {
        CurrentViewMode = (ViewMode)(((int)CurrentViewMode + 1) % Enum.GetValues<ViewMode>().Length);
        _playerFollowCamera.ResetCollision();
        _watchCamera.Reset();
        _freelookCamera.Reset();
    }

    public void Update(
        PerspectiveCamera camera,
        BackendCar car,
        bool carCamHeld = false,
        Vector3? arrowTarget = null,
        int? lookback = null,
        ITransform? presentationTarget = null,
        BackendStage? stage = null
    )
    {
        var targetTransform = presentationTarget ?? car;

        if (carCamHeld && arrowTarget is { } target)
        {
            _playerFollowCamera.FollowTarget(
                camera,
                targetTransform,
                (float)car.CarPhysics.Cxz,
                (float)car.CarPhysics.Speed,
                car.Stats.Swits[2],
                target,
                stage
            );

            return;
        }

        switch (carCamHeld ? ViewMode.Follow : CurrentViewMode)
        {
            case ViewMode.Follow:
                _playerFollowCamera.Follow(
                    camera,
                    targetTransform,
                    (float)car.CarPhysics.Cxz,
                    lookback ?? car.Control.Lookback,
                    (float)car.CarPhysics.Speed,
                    car.Stats.Swits[2],
                    stage
                );

                break;
            case ViewMode.FollowStatic:
                _playerFollowCamera.Follow(
                    camera,
                    targetTransform,
                    (float)car.CarPhysics.StaticCameraXz,
                    lookback ?? car.Control.Lookback,
                    (float)car.CarPhysics.Speed,
                    car.Stats.Swits[2],
                    stage
                );

                break;
            case ViewMode.Around:
                _playerAroundCamera.Around(camera, targetTransform);

                break;
            case ViewMode.Watch:
                _watchCamera.Watch(camera, targetTransform, (float)car.CarPhysics.Mxz);

                break;
            case ViewMode.Freelook:
                _freelookCamera.Fly(camera, Navigation);

                break;
        }
    }
}
