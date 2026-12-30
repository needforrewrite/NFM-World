using NFMWorldLibrary.Backend;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using NFMWorldLibrary.Rendering;
using BoundingSphere = Maxine.Extensions.Mathematics.BoundingSphere;

namespace NFMWorld;

public class StageObjectGameObject : MeshedGameObject, IDisposable
{
    private readonly StageObject _obj;
    protected override float UniformScale => _obj.Scale;
    private readonly CollisionDebugMesh? _collisionDebug;
    private readonly Mesh? _checkpointBounds;
    private readonly ResourceLease<Mesh>? _checkpointBoundsLease;
    private bool _disposed;
    private Mesh? _damageMesh;
    private Mesh? _undamagedMesh;
    private int _visibleDamage;

    private const int BlinkTicks = 16;
    private ResourceLease<Mesh>? _warningMesh;
    private Mesh? _plainMesh;
    private int _warnedTicks;

    private static readonly Rad3d CheckpointBoundsModel = new(
        [
            new Rad3dPoly(
                new Color3(31, 107, 255),
                null,
                PolyType.Flat,
                null,
                0,
                [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)],
                [0, 1, 2, 0, 2, 3]
            )
        ],
        false,
        "checkpoint-trigger-bounds"
    );

    public StageObjectGameObject(Mesh mesh, StageObject obj) : base(mesh, obj.Position, obj.Rotation)
    {
        mesh.IsStagePiece = true;
        _obj = obj;
        _collisionDebug = new CollisionDebugMesh(obj.Boxes)
        {
            Parent = this
        };
        Children = [_collisionDebug];

        var name = obj.Rad.ArchivePieceName ?? obj.FileName;
        var modelName = name.AsSpan(name.LastIndexOf('/') + 1);

        if (obj.Kind == AiNodeKind.CheckPoint
            && (obj.OriginalPlacement.CustomTriggerBounds.HasValue
                || !modelName.Contains("checkpoint", StringComparison.OrdinalIgnoreCase)))
        {
            _checkpointBoundsLease = StageMeshCache.Acquire(CheckpointBoundsModel);
            _checkpointBounds = _checkpointBoundsLease.Value;
            _checkpointBounds.OverlayMode = PolyOverlayMode.DepthRead;
        }
    }

    public override void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        base.SubmitDraws(queue, camera, lighting, pass);

        if (!pass.IsShadow && Glow == true && _checkpointBounds is { } bounds)
        {
            var trigger = _obj.OriginalPlacement.CustomTriggerBounds;
            var area = trigger ?? StageTriggerBounds.CheckpointDefault;
            var halfSize = area.HalfSize;
            var placement = trigger.HasValue
                ? Matrix.CreateRotationY(-(float)_obj.Rotation.Yaw.Radians) * Matrix.CreateTranslation(MatrixWorld.Translation)
                : MatrixWorld;
            var world = Matrix.CreateScale(halfSize.X, halfSize.Y, 1) * Matrix.CreateTranslation(area.Offset) * placement;
            bounds.SubmitRenderables(
                queue,
                lighting,
                false,
                new BoundingSphere(world.Translation, MathF.Sqrt(halfSize.X * halfSize.X + halfSize.Y * halfSize.Y)),
                RenderBucket.CheckpointBounds,
                world,
                Layer ?? 0,
                getsShadowed: false,
                alphaOverride: 0.25f,
                isFullbright: true
            );
        }
    }

    public override void GameTick(BackendStage? stage = null)
    {
        base.GameTick(stage);
        Position = _obj.Position;
        Rotation = _obj.Rotation;
        TickWarning();

        if (_visibleDamage == _obj.Damage)
            return;
        _visibleDamage = _obj.Damage;

        if (_obj.Damage == 0)
        {
            if (ReferenceEquals(Mesh, _damageMesh))
                Mesh = _undamagedMesh!;
            _damageMesh?.Dispose();
            _damageMesh = null;
            _undamagedMesh = null;

            return;
        }

        var polys = StageObjectDamage.Deform(_obj);

        if (_damageMesh is null)
        {
            _undamagedMesh = Mesh;
            _damageMesh = new Mesh(new Rad3d(polys, _obj.Rad.CastsShadow, _obj.FileName)) { IsStagePiece = true };
        }
        else
        {
            _damageMesh.Polys = polys;
            _damageMesh.RebuildMesh();
        }

        _damageMesh.MaxRadius = _obj.MaxRadius + 240;
        Mesh = _damageMesh;
    }

    /// <summary>Blinks red while the piece is about to fall away.</summary>
    private void TickWarning()
    {
        if (!_obj.AboutToCollapse)
            _warnedTicks = 0;
        var red = _obj.AboutToCollapse && _warnedTicks++ / BlinkTicks % 2 == 0;

        if (red == _plainMesh is not null)
            return;

        if (!red)
        {
            Mesh = _plainMesh!;
            _plainMesh = null;

            return;
        }

        if (_warningMesh is null)
        {
            _warningMesh = StageMeshCache.Acquire(
                new Rad3d(
                    [
                        .. _obj.Rad.Polys.Select(poly => poly with
                            {
                                Color = new Color3(235, (short)(poly.Color.G / 4), (short)(poly.Color.B / 4))
                            }
                        )
                    ],
                    _obj.Rad.CastsShadow,
                    _obj.Rad.FileName
                )
            );
            _warningMesh.Value.IsStagePiece = true;
        }

        _plainMesh = Mesh;
        Mesh = _warningMesh.Value;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DisposeOwnedResources();
        GC.SuppressFinalize(this);
    }

    protected virtual void DisposeOwnedResources()
    {
        _collisionDebug?.Dispose();
        _checkpointBoundsLease?.Dispose();
        _damageMesh?.Dispose();
        _warningMesh?.Dispose();
    }
}
