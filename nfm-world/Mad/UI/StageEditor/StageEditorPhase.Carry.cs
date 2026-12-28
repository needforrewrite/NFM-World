using System.Runtime.CompilerServices;
using Maxine.Extensions;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    /// <summary>Copies held under the cursor. A source is null for pieces that never were in a stage.</summary>
    private sealed record CarriedGroup(
        (int Id, PiecePlacement Placement, WeakReference<StagePieceInstance>? Source)[] Pieces,
        GroupSnapshot[] Groups,
        f64Vector3 Anchor,
        string? NewGroupName
    );

    private CarriedGroup? _carried;
    private bool _pickingMirrorPoint;
    private readonly ConditionalWeakTable<Rad3d, StrongBox<StageMirror.Match>> _mirrorMatches = new();

    private bool IsPlacingPieces => PendingPart is not null || _carried is not null;

    private void BeginCarry(
        (int Id, PiecePlacement Placement, WeakReference<StagePieceInstance>? Source)[] pieces,
        GroupSnapshot[] groups,
        string? newGroupName
    )
    {
        if (!HasActiveStage || pieces.Length == 0)
            return;

        CancelPlacement();
        _isSwapMode = false;
        _pendingPlacementYaw = 0;
        // Y grows downward, so the lowest piece has the largest one.
        var anchor = new f64Vector3(
            (fix64)pieces.Average(piece => (double)piece.Placement.Position.X),
            pieces.Max(piece => piece.Placement.Position.Y),
            (fix64)pieces.Average(piece => (double)piece.Placement.Position.Z)
        );
        _pendingPlacementYOff = (int)((double)anchor.Y - World.Ground);
        _carried = new CarriedGroup(pieces, groups, anchor, newGroupName);
        Touch();
    }

    private PiecePlacement PlaceCarried(PiecePlacement piece, CarriedGroup carried)
    {
        var turned = PieceGizmo.Rotate(piece, carried.Anchor, GizmoAxis.RotY, (fix64)_pendingPlacementYaw, group: true);

        return turned with { Position = turned.Position + (_pendingPlacementPos - carried.Anchor) };
    }

    /// <summary>
    /// What a click adds: the piece or group under the cursor, then one row per mirrored copy. A copy that
    /// would cover a piece of an earlier row is null.
    /// </summary>
    private List<PiecePlacement?[]> PendingCopies()
    {
        if (ActiveTab is not { } tab)
            return [];

        PiecePlacement?[] placed;

        if (_carried is { } carried)
            placed = carried.Pieces.Select(piece => (PiecePlacement?)PlaceCarried(piece.Placement, carried)).ToArray();
        else if (PendingPart is { } part)
            placed =
            [
                new PiecePlacement(
                    PiecePlacementType.CollisionObject,
                    part,
                    _pendingPlacementPos,
                    new f64Euler(
                        f64AngleSingle.FromDegrees((fix64)_pendingPlacementYaw),
                        f64AngleSingle.ZeroAngle,
                        f64AngleSingle.ZeroAngle
                    )
                )
            ];
        else
            return [];

        var copies = new List<PiecePlacement?[]> { placed };
        if (tab.MirrorX)
            Reflect(x: true, z: false);
        if (tab.MirrorZ)
            Reflect(x: false, z: true);
        if (tab.MirrorX && tab.MirrorZ)
            Reflect(x: true, z: true);

        return copies;

        void Reflect(bool x, bool z)
        {
            var row = new PiecePlacement?[placed.Length];

            for (var i = 0; i < row.Length; i++)
            {
                var piece = placed[i]!.Value;
                var copy = StageMirror.Reflect(piece, x, z, tab.MirrorOrigin, MirrorMatch(piece.Object));
                if (!copies.Any(other => other.Any(p => p is { } earlier && StageMirror.Coincides(copy, earlier))))
                    row[i] = copy;
            }

            copies.Add(row);
        }
    }

    private StageMirror.Match MirrorMatch(Rad3d part)
        => _mirrorMatches.GetValue(part, key => new(StageMirror.Find(key, _availableParts))).Value;

    private void SnapCarried(StageEditorTab tab, CarriedGroup carried)
    {
        var points = new PieceGizmo.SnapPoints();
        foreach (var piece in carried.Pieces)
            points.Add(PlaceCarried(piece.Placement, carried), selected: true);
        foreach (var piece in tab.ScenePieces)
            points.Add(piece.PiecePlacement, selected: false);
        if (points.FindTranslation(f64Vector3.Zero) is { } delta)
            _pendingPlacementPos += delta;
    }

    private void PlacePending()
    {
        if (ActiveTab is not { Stage: { } stage } tab)
            return;

        var copies = PendingCopies();

        if (_carried is { } carried)
        {
            InsertPieces(carried, copies);

            return;
        }

        if (copies.Count == 0)
            return;

        PushUndoSnapshot();
        tab.SelectedPieceIds.Clear();
        tab.SelectedWallId = -1;
        tab.ActiveDeathZoneId = -1;

        foreach (var copy in copies)
        {
            if (copy[0] is not { } placement)
                continue;
            var mesh = StageObject.CreateDefaultObject(placement.Object, placement.Position, placement.Rotation);
            var instance = new StagePieceInstance(mesh, tab.GetNextPieceId());
            tab.ScenePieces.Add(instance);
            stage.Pieces.Add(mesh);
            tab.SelectedPieceIds.Add(instance.Id);
            if (tab.SelectedPieceIds.Count == 1)
                tab.ActivePieceId = instance.Id;
        }

        tab.HasUnsavedChanges = true;
        RebuildClientRenderer();
    }

    /// <summary>Adds copies of a group, one row of placements per copy, as a single undo step.</summary>
    private void InsertPieces(CarriedGroup source, IReadOnlyList<PiecePlacement?[]> copies)
    {
        if (ActiveTab is not { Stage: not null } tab || source.Pieces.Length == 0)
            return;

        PushUndoSnapshot();
        tab.SelectedPieceIds.Clear();
        tab.SelectedWallId = -1;
        tab.ActiveDeathZoneId = -1;
        var nextId = tab.GetNextPieceId();

        var sources = source.Pieces
            .Where(piece => piece.Source is { } reference
                            && reference.TryGetTarget(out var original)
                            && ReferenceEquals(tab.ScenePieces.GetValueOrDefault(piece.Id), original)
            )
            .Select(piece => piece.Id).ToHashSet();
        var wholeGroups = source.Groups.SelectMany(group => group.PieceIds).ToHashSet();
        int insertAt = HierarchyOrder.AfterSources(tab.ScenePieces.Select(piece => piece.Id), sources);

        foreach (var copy in copies)
        {
            var pastedIds = new Dictionary<int, int>(source.Pieces.Length);

            for (var i = 0; i < source.Pieces.Length; i++)
            {
                if (copy[i] is not { } copied)
                    continue;
                var placement = copied with { IsWall = false, WallSide = null };
                var mesh = new StageObject(placement.Object, placement.Position, placement.Rotation, placement);
                var instance = new StagePieceInstance(mesh, nextId++);
                tab.ScenePieces.Insert(insertAt++, instance);
                tab.SelectedPieceIds.Add(instance.Id);
                tab.ActivePieceId = instance.Id;
                pastedIds.Add(source.Pieces[i].Id, instance.Id);
            }

            if (pastedIds.Count == 0)
                continue;

            if (source.NewGroupName is { } name)
            {
                tab.HierarchyGroups.Add(
                    new HierarchyGroup { Id = tab.GetNextGroupId(), Name = name, PieceIds = pastedIds.Values.ToList() }
                );

                continue;
            }

            foreach (var group in tab.HierarchyGroups)
            {
                var members = group.PieceIds.Where(id => sources.Contains(id) && !wholeGroups.Contains(id)).ToArray();
                if (members.Length > 0)
                    group.PieceIds.InsertRange(
                        group.PieceIds.IndexOf(members[^1]) + 1,
                        members.Where(pastedIds.ContainsKey).Select(id => pastedIds[id])
                    );
            }

            foreach (var group in source.Groups)
            {
                var members = group.PieceIds.Where(pastedIds.ContainsKey).Select(id => pastedIds[id]).ToList();

                if (members.Count == 0)
                    continue;
                int index = group.PieceIds.Any(sources.Contains)
                    ? HierarchyGroupIndex(tab, group.Id) : -1;
                int position = index < 0 ? tab.HierarchyGroups.Count : index + 1;
                if (index >= 0 && position <= tab.UngroupedOrderIndex)
                    tab.UngroupedOrderIndex++;
                tab.HierarchyGroups.Insert(position, new HierarchyGroup
                {
                    Id = tab.GetNextGroupId(),
                    Name = group.Name,
                    PieceIds = members,
                    IsExpanded = group.IsExpanded
                });
            }
        }

        SyncStagePieceOrder(tab);
        tab.HasUnsavedChanges = true;
        RebuildClientRenderer();
    }

    private void RenderPlacementPreview(ICommandBuffer cb)
    {
        var fill = new Color(0.3f, 0.8f, 1.0f, 0.35f);
        var wire = new Color(0.1f, 0.9f, 1.0f, 1.0f);

        foreach (var group in PendingCopies().SelectMany(copy => copy).OfType<PiecePlacement>()
            .GroupBy(piece => piece.Object, ReferenceEqualityComparer.Instance))
        {
            var ghosts = group.Select(piece => new Debug.GhostInstance(
                    Matrix.CreateScale(piece.Scale)
                    * Matrix.CreateFromEuler((Euler)piece.Rotation)
                    * Matrix.CreateTranslation((Vector3)piece.Position),
                    fill,
                    wire
                )
            ).ToArray();
            Debug.RenderGhosts(cb, GameSparker.GraphicsDevice, (Rad3d)group.Key!, ghosts, activeCamera);
        }
    }

    private void RenderMirrorLines(ICommandBuffer cb, StageEditorTab tab)
    {
        const float reach = 200_000;
        var color = new Color(0.1f, 0.9f, 1.0f, 1.0f);
        var y = World.Ground - 20f;
        var lines = new List<PositionColorVertex>(4);

        if (tab.MirrorX)
        {
            lines.Add(new(new Vector3(tab.MirrorOrigin.X, y, -reach), color));
            lines.Add(new(new Vector3(tab.MirrorOrigin.X, y, reach), color));
        }

        if (tab.MirrorZ)
        {
            lines.Add(new(new Vector3(-reach, y, tab.MirrorOrigin.Y), color));
            lines.Add(new(new Vector3(reach, y, tab.MirrorOrigin.Y), color));
        }

        Debug.DrawLines(
            cb,
            _graphicsDevice,
            lines.ToArray(),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }

    private void SetMirrorPoint(int x, int y)
    {
        var id = PerformRayPicking(x, y);

        if (ActiveTab is not { } tab || tab.ScenePieces.GetValueOrDefault(id) is not { } piece)
            return;

        tab.MirrorOrigin = new Vector2((float)piece.Position.X, (float)piece.Position.Z);
        _pickingMirrorPoint = false;
        Touch();
    }
}
