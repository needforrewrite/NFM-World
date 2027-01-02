using FixedMathSharp;
using NFMWorld.Interp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Util;

namespace NFMWorld;

public abstract class Transform : ITransform
{
    public readonly record struct TransformState(Vector3d Position, f64Euler Rotation);

    public TransformState PreviousState { get; private set; }

    private bool _hasLocalMatrix;
    private TransformState _localState;
    private Matrix _localMatrix;
    private float _localScale = 1;
    private Vector3 _modelOffset;
    protected virtual float UniformScale => 1;
    protected virtual Vector3 ModelOffset => default;
    private Transform? _matrixParent;
    private ulong _parentMatrixVersion;
    private ulong _matrixVersion;

    public abstract IReadOnlyList<ITransform> ChildTransforms { get; }

    public Vector3d Position { get; set; } = Vector3d.Zero;
    public f64Euler Rotation { get; set; } = new();
    public Transform? Parent { get; set; }

    public Vector3d PositionWithoutInterpolation
    {
        set
        {
            PreviousState = PreviousState with { Position = value };
            Position = value;
        }
    }

    public f64Euler RotationWithoutInterpolation
    {
        set
        {
            PreviousState = PreviousState with { Rotation = value };
            Rotation = value;
        }
    }

    ITransform? ITransform.Parent => Parent;

    public Matrix MatrixWorld { get; private set; }

    public virtual void GameTick(BackendStage? stage = null)
    {
        PreviousState = new TransformState(Position, Rotation);
    }

    public virtual void OnBeforeRender(float alpha)
    {
        // Only stationary local poses are independent of render alpha.
        var stationary = Position == PreviousState.Position && SameRotation(Rotation, PreviousState.Rotation);
        var modelOffset = ModelOffset;
        var localChanged = !stationary
                           || _localScale != UniformScale
                           || _modelOffset != modelOffset
                           || !_hasLocalMatrix
                           || Position != _localState.Position
                           || !SameRotation(Rotation, _localState.Rotation);

        if (localChanged)
        {
            var interpolatedPosition = Interpolation.InterpolateCoord((Vector3)Position, (Vector3)PreviousState.Position, alpha);
            var interpolatedRotation = Interpolation.InterpolateEuler((Euler)Rotation, (Euler)PreviousState.Rotation, alpha);
            _localMatrix = CreateRotationMatrix(interpolatedRotation) * Matrix.CreateTranslation(interpolatedPosition);
            _localScale = UniformScale;
            if (_localScale != 1)
                _localMatrix = Matrix.CreateScale(_localScale) * _localMatrix;
            _modelOffset = modelOffset;
            if (_modelOffset != default)
                _localMatrix = Matrix.CreateTranslation(_modelOffset) * _localMatrix;
            _localState = new TransformState(Position, Rotation);
            _hasLocalMatrix = stationary;
        }

        var parentVersion = Parent?._matrixVersion ?? 0;

        if (!localChanged && ReferenceEquals(Parent, _matrixParent) && parentVersion == _parentMatrixVersion)
            return;

        MatrixWorld = Parent is { } parent ? _localMatrix * parent.MatrixWorld : _localMatrix;
        _matrixParent = Parent;
        _parentMatrixVersion = parentVersion;
        _matrixVersion = unchecked(_matrixVersion + 1);
    }

    protected virtual Matrix CreateRotationMatrix(Euler rotation) => Matrix.CreateFromEuler(rotation);

    private static bool SameRotation(f64Euler left, f64Euler right)
        => left.Yaw.Degrees == right.Yaw.Degrees
           && left.Pitch.Degrees == right.Pitch.Degrees
           && left.Roll.Degrees == right.Roll.Degrees;
}
