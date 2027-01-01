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
    private const int MaxHistoryDepth = 64;

    private static void PushHistory(Stack<EditorSnapshot> stack, EditorSnapshot snapshot)
    {
        if (stack.Count >= MaxHistoryDepth)
        {
            var keep = stack.ToArray();
            stack.Clear();
            for (int i = keep.Length - 2; i >= 0; i--)
                stack.Push(keep[i]);
        }

        stack.Push(snapshot);
    }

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

        var groups = tab.HierarchyGroups.Select(group => new GroupSnapshot(group)).ToArray();

        return new GeometrySnapshot(
            pieces,
            walls,
            tab.Stage?.StageLoader.BorderModel,
            zones,
            tab.CampSpots.Select(camp => camp.Spot).ToArray(),
            groups,
            tab.UngroupedOrderIndex
        );
    }

    private void PushUndoSnapshot(bool startingGrid = false)
    {
        if (ActiveTab is not { } tab)
            return;
        var history = _editorHistories.GetValue(tab, static _ => new EditorHistory());
        PushHistory(history.Undo, CaptureEditorSnapshot(tab, startingGrid));
        history.Redo.Clear();
    }

    private sealed record SnapIntensitySnapshot(int Red, int Green, int Blue) : EditorSnapshot;

    private static SnapIntensitySnapshot CaptureSnapIntensity(StageEditorTab tab)
        => new(tab.SnapA, tab.SnapB, tab.SnapC);

    private void PushSnapIntensity(StageEditorTab tab)
    {
        var history = _editorHistories.GetValue(tab, static _ => new EditorHistory());
        PushHistory(history.Undo, CaptureSnapIntensity(tab));
        history.Redo.Clear();
    }

    private sealed record WaterColorsSnapshot(
        Color3? Shallow,
        Color3? Deep,
        Color3? Sand,
        float? Grace,
        float? Transparency,
        int? SeabedDepth,
        int? DrownDepth
    ) : EditorSnapshot;

    private static WaterColorsSnapshot CaptureWaterColors(StageEditorTab tab)
    {
        var land = tab.Stage!.StageLoader;

        return new(
            land.ShallowWater,
            land.DeepWater,
            land.SandColor,
            land.WaterGraceSeconds,
            land.WaterTransparency,
            land.SeabedDepth,
            land.DrownDepth
        );
    }

    private void PushWaterColors(StageEditorTab tab)
    {
        var history = _editorHistories.GetValue(tab, static _ => new EditorHistory());
        PushHistory(history.Undo, CaptureWaterColors(tab));
        history.Redo.Clear();
    }

    private static EditorSnapshot CaptureCurrent(StageEditorTab tab, EditorSnapshot snapshot) => snapshot switch
    {
        SnapIntensitySnapshot => CaptureSnapIntensity(tab),
        WaterColorsSnapshot => CaptureWaterColors(tab),
        TerrainSnapshot => CaptureTerrain(tab),
        _ => CaptureEditorSnapshot(tab, snapshot is StartingGridSnapshot)
    };

    private void ApplySnapshot(EditorSnapshot state)
    {
        if (ActiveTab?.Stage == null)
            return;

        if (state is SnapIntensitySnapshot snap)
        {
            ActiveTab.SnapA = snap.Red;
            ActiveTab.SnapB = snap.Green;
            ActiveTab.SnapC = snap.Blue;
            StageEnvironmentChanged();

            return;
        }

        if (state is WaterColorsSnapshot colors)
        {
            var land = ActiveTab.Stage.StageLoader;
            var wasTransparent = land.WaterTransparency is > 0;
            var oldSeabed = land.SeabedFloorY;
            land.ShallowWater = colors.Shallow;
            land.DeepWater = colors.Deep;
            land.SandColor = colors.Sand;
            land.WaterGraceSeconds = colors.Grace;
            land.WaterTransparency = colors.Transparency;
            land.SeabedDepth = colors.SeabedDepth;
            land.DrownDepth = colors.DrownDepth;
            if (wasTransparent != (colors.Transparency is > 0) || oldSeabed != land.SeabedFloorY)
                StageGroundChanged();
            else
                StagePropertyChanged();

            return;
        }

        if (state is TerrainSnapshot terrain)
        {
            var land = ActiveTab.Stage.StageLoader;
            land.TerrainData = terrain.Data;
            land.SandMapData = terrain.SandMap;
            land.FlatIsland = terrain.Island;
            land.OceanOnly = terrain.Ocean;
            land.Islands = terrain.Islands;
            _islandError = null;
            land.Beach = terrain.Beach;
            land.BeachExtension = terrain.Extension;
            land.BeachAngle = terrain.Angle;
            land.SeaLevel = terrain.Level;
            StageGroundChanged();

            return;
        }

        if (state is StartingGridSnapshot grid)
        {
            ActiveTab.Starts = [.. grid.Starts];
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
        bool wallsChanged = !currentWalls.SequenceEqual(snapshot.Walls)
                            || ActiveTab.Stage?.StageLoader.BorderModel
                            != snapshot.BorderModel;
        if (ActiveTab.Stage is { } stageForWalls)
            stageForWalls.StageLoader.BorderModel = snapshot.BorderModel;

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

        var groups = snapshot.Groups.Select(group => new HierarchyGroup
        {
            Id = group.Id,
            Name = group.Name,
            PieceIds = [.. group.PieceIds],
            IsExpanded = ActiveTab.HierarchyGroups.GetValueOrDefault(group.Id)?.IsExpanded ?? group.IsExpanded
        }).ToArray();
        ActiveTab.HierarchyGroups.Clear();
        ActiveTab.HierarchyGroups.AddRange(groups);
        ActiveTab.UngroupedOrderIndex = snapshot.UngroupedOrderIndex;

        if (wallsChanged)
        {
            var rebuiltWalls = KeyedCollection.From<int, EditorStageWall>(w => w.Id);
            foreach (var wall in snapshot.Walls)
                rebuiltWalls.Add(new EditorStageWall(wall.Direction, wall.Count, wall.Position, wall.Offset, wall.Id));
            ActiveTab.StageWalls = rebuiltWalls;
        }

        ActiveTab.DeathZones = [.. snapshot.DeathZones
            .Select(zone => new EditorDeathZone(zone.Zone) { Id = zone.Id })];

        var activeCamp = ActiveTab.ActiveCampSpot is { } camp ? ActiveTab.CampSpots.IndexOf(camp) : -1;

        if (ActiveTab.DeathZones.All(zone => zone.Id != ActiveTab.ActiveDeathZoneId))
            ActiveTab.ActiveDeathZoneId = -1;

        ActiveTab.CampSpots = [.. snapshot.CampSpots.Select(spot => new EditorCampSpot(spot))];
        SyncTriggers();

        ActiveTab.ActivePieceId = -1;
        ActiveTab.SelectedWallId = -1;
        ActiveTab.SelectedPieceIds.Clear();

        if (activeCamp >= 0 && activeCamp < ActiveTab.CampSpots.Count)
            ActiveTab.SelectCampSpot(ActiveTab.CampSpots[activeCamp], ActiveTab.CampAreaSelected);
        ActiveTab.HasUnsavedChanges = true;

        if (needsRebuild)
            RebuildClientRenderer();
        else if (wallsChanged)
            RebuildAllWalls();
        else
            RecreatePolys(boundsOnly: true);
    }

    private void PerformUndo()
    {
        CancelStartingGridDrag();

        if (ActiveTab is not { } tab
            || !_editorHistories.TryGetValue(tab, out var history)
            || !history.Undo
            .TryPop(out var snapshot))
            return;
        PushHistory(history.Redo, CaptureCurrent(tab, snapshot));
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
        PushHistory(history.Undo, CaptureCurrent(tab, snapshot));
        ApplySnapshot(snapshot);
    }

    // ── Hierarchy reordering ─────────────────────────────────────────────────
}
