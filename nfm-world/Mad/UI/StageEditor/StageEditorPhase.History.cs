using System.Runtime.CompilerServices;
using Maxine.Extensions;
using Maxine.Extensions.Collections;
using NFMWorldLibrary.Backend;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private sealed class EditorHistory
    {
        public readonly Stack<EditorSnapshot> Undo = new();
        public readonly Stack<EditorSnapshot> Redo = new();
    }

    private readonly ConditionalWeakTable<StageEditorTab, EditorHistory> _editorHistories = new();

    private static WallSnapshot CreateWallSnapshot(EditorStageWall wall)
        => new(wall.Id, wall.Direction, wall.Count, wall.Position, wall.Offset);

    private static EditorSnapshot CaptureEditorSnapshot(StageEditorTab tab, bool startingGrid)
    {
        if (startingGrid)
            return new StartingGridSnapshot(tab.Starts.ToArray());

        var pieces = tab.ScenePieces
            .Select(p => new PieceSnapshot(p.PiecePlacement, p.Obj, p.Id))
            .ToList();

        var walls = tab.StageWalls
            .Select(CreateWallSnapshot)
            .ToList();

        var zones = tab.DeathZones
            .Select(zone => new DeathZoneSnapshot(zone.Id, zone.ToDeathZone()))
            .ToList();

        return new GeometrySnapshot(pieces, walls, zones);
    }

    private void PushUndoSnapshot(bool startingGrid = false)
    {
        if (ActiveTab is not { } tab)
            return;
        var history = _editorHistories.GetValue(tab, static _ => new EditorHistory());
        history.Undo.Push(CaptureEditorSnapshot(tab, startingGrid));
        history.Redo.Clear();
    }

    private void ApplySnapshot(EditorSnapshot state)
    {
        if (ActiveTab?.Stage == null)
            return;

        if (state is StartingGridSnapshot grid)
        {
            ActiveTab.Starts = grid.Starts.ToList();
            if (ActiveTab.SelectedStartSlot.Value >= GetStartingGridSize(ActiveTab))
                ActiveTab.SelectedStartSlot.Value = -1;
            ActiveTab.StartingGridRevision.Value++;
            ActiveTab.HasUnsavedChanges = true;
            Touch();

            return;
        }

        var snapshot = (GeometrySnapshot)state;
        var currentObjs = new HashSet<StageObject?>(ActiveTab.ScenePieces.Select(p => p.Obj));
        var snapshotObjs = new HashSet<StageObject?>(snapshot.Pieces.Select(p => p.Obj));
        bool needsRebuild = !currentObjs.SetEquals(snapshotObjs);

        var currentWalls = ActiveTab.StageWalls.Select(CreateWallSnapshot).ToList();
        bool wallsChanged = currentWalls.Count != snapshot.Walls.Count || !currentWalls.SequenceEqual(snapshot.Walls);

        // Rebuild Stage.pieces to match snapshot order (for Save correctness)

        if (needsRebuild)
        {
            ActiveTab.Stage.Pieces.Clear();
            foreach (var s in snapshot.Pieces)
                ActiveTab.Stage.Pieces.Add(s.Obj);
        }

        // Rebuild ScenePieces list
        var newPieces = snapshot.Pieces.Select(s =>
            {
                var existing = ActiveTab.ScenePieces.GetValueOrDefault(s.Id);

                if (existing is not null && existing.Obj == s.Obj)
                {
                    existing.PiecePlacement = s.Piece;

                    return existing;
                }

                // Piece was deleted — resurrect it
                var inst = new StagePieceInstance(s.Obj, s.Id)
                {
                    PiecePlacement = s.Piece,
                };

                return inst;
            }
        ).ToArray();

        ActiveTab.ScenePieces.Clear();
        ActiveTab.ScenePieces.AddRange(newPieces);

        // Undo can remove pieces outside DeleteSelection; drop ids that no longer exist, or a
        // later piece that reuses the id would appear inside the old group.
        var liveIds = new HashSet<int>(ActiveTab.ScenePieces.Select(p => p.Id));
        foreach (var group in ActiveTab.HierarchyGroups)
            group.PieceIds.RemoveAll(id => !liveIds.Contains(id));

        if (wallsChanged)
        {
            var rebuiltWalls = KeyedCollection.From<int, EditorStageWall>(w => w.Id);
            foreach (var wall in snapshot.Walls)
                rebuiltWalls.Add(new EditorStageWall(wall.Direction, wall.Count, wall.Position, wall.Offset, wall.Id));
            ActiveTab.StageWalls = rebuiltWalls;
        }

        ActiveTab.DeathZones = snapshot.DeathZones
            .Select(zone => new EditorDeathZone(zone.Zone) { Id = zone.Id })
            .ToList();

        if (ActiveTab.DeathZones.All(zone => zone.Id != ActiveTab.ActiveDeathZoneId))
            ActiveTab.ActiveDeathZoneId = -1;

        SyncDeathZones();

        ActiveTab.ActivePieceId = -1;
        ActiveTab.SelectedWallId = -1;
        ActiveTab.SelectedPieceIds.Clear();
        ActiveTab.HasUnsavedChanges = true;

        if (needsRebuild)
            RebuildClientRenderer();
        else if (wallsChanged)
            RebuildAllWalls();
    }

    private void PerformUndo()
    {
        CancelStartingGridDrag();

        if (ActiveTab is not { } tab
            || !_editorHistories.TryGetValue(tab, out var history)
            || !history.Undo
            .TryPop(out var snapshot))
            return;
        history.Redo.Push(CaptureEditorSnapshot(tab, snapshot is StartingGridSnapshot));
        ApplySnapshot(snapshot);
    }

    private void PerformRedo()
    {
        CancelStartingGridDrag();

        if (ActiveTab is not { } tab
            || !_editorHistories.TryGetValue(tab, out var history)
            || !history.Redo
            .TryPop(out var snapshot))
            return;
        history.Undo.Push(CaptureEditorSnapshot(tab, snapshot is StartingGridSnapshot));
        ApplySnapshot(snapshot);
    }

    // ── Hierarchy reordering ─────────────────────────────────────────────────
}
