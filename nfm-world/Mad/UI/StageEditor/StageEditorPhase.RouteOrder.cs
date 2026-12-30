using System.Runtime.InteropServices;
using Maxine.Extensions;
using NFMWorld.DriverInterface;
using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private const string RouteGroupName = "Driving order";

    /// <summary>The pieces picked so far while the driving order tool is open.</summary>
    private List<int>? _routeOrder;

    private void BeginRouteOrder()
    {
        if (ActiveTab is not { } tab)
            return;

        CancelPlacement();
        _isSwapMode = false;
        _paintTarget.Value = null;
        tab.SelectedPieceIds.Clear();
        tab.ActivePieceId = -1;
        tab.SelectedWallId = -1;
        tab.ActiveDeathZoneId = -1;
        _routeOrder = [];
        Touch();
    }

    private static List<(int Id, PiecePlacement Placement)> RoutePieces(StageEditorTab tab)
        => PieceGroupsInSaveOrder(tab)
            .SelectMany(group => group.Pieces)
            .Select(piece => (piece.Id, piece.PiecePlacement))
            .ToList();

    private void PickRoutePiece(int x, int y)
    {
        var id = PerformRayPicking(x, y);

        if (_routeOrder is not { } route || ActiveTab is not { } tab || id < 0)
            return;

        if (!route.Remove(id) && !StageRouteOrder.RepairIds(RoutePieces(tab)).Contains(id))
            route.Add(id);
        Touch();
    }

    private void UndoRoutePick()
    {
        if (_routeOrder is { Count: > 0 } route)
            route.RemoveAt(route.Count - 1);
        Touch();
    }

    private int MissingRouteCheckpoints()
        => _routeOrder is { } route && ActiveTab is { } tab
            ? tab.ScenePieces.Count(piece => piece.PiecePlacement.Type == PiecePlacementType.CheckPoint && !route.Contains(piece.Id))
            : 0;

    private void ApplyRouteOrder()
    {
        if (_routeOrder is not { Count: > 0 } route || ActiveTab is not { Stage: not null } tab)
            return;

        if (MissingRouteCheckpoints() > 0)
        {
            GameSparker.MessageWindow.ShowMessage("Driving order", "Every checkpoint must be in the driving order.");

            return;
        }

        PushUndoSnapshot();
        foreach (var (id, placement) in StageRouteOrder.Apply(RoutePieces(tab), route))
            if (tab.ScenePieces.GetValueOrDefault(id) is { } piece && piece.PiecePlacement != placement)
                piece.PiecePlacement = placement;

        // The file follows the hierarchy, so the route needs a group of its own in front.
        foreach (var other in tab.HierarchyGroups)
            other.PieceIds.RemoveAll(route.Contains);

        var ids = route.Where(id => tab.ScenePieces.GetValueOrDefault(id) is not null).ToList();
        var group = tab.HierarchyGroups.FirstOrDefault(existing => existing.Name == RouteGroupName);

        if (group is null)
            group = new HierarchyGroup { Id = tab.GetNextGroupId(), Name = RouteGroupName };
        else
        {
            var index = HierarchyGroupIndex(tab, group.Id);
            tab.HierarchyGroups.RemoveAt(index);
            if (tab.UngroupedOrderIndex > index)
                tab.UngroupedOrderIndex--;
        }

        group.PieceIds = ids;
        tab.HierarchyGroups.Insert(0, group);
        if (tab.UngroupedOrderIndex >= 0)
            tab.UngroupedOrderIndex++;

        ReorderScenePiecesForGroupOrder();
        SyncStagePieceOrder(tab);
        tab.HasUnsavedChanges = true;
        _routeOrder = null;
        RebuildClientRenderer();
        Touch();
    }

    private void RenderRouteOrder(ICommandBuffer cb, StageEditorTab tab, List<int> route)
    {
        var pieces = route.Select(id => tab.ScenePieces.GetValueOrDefault(id)).OfType<StagePieceInstance>().ToArray();
        _aiPathVertices.Clear();
        Vector3? last = null;

        foreach (var piece in pieces)
        {
            var point = (Vector3)piece.Position - new Vector3(0, 100, 0);
            AddAiMarker(point, piece.PiecePlacement.Type == PiecePlacementType.CheckPoint ? CheckpointColor : RouteColor);
            if (last is { } previous)
                AddAiArrow(previous, point, RouteColor);
            last = point;
        }

        Debug.DrawLines(
            cb,
            _graphicsDevice,
            CollectionsMarshal.AsSpan(_aiPathVertices),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
        Debug.RenderHighlights(cb, _graphicsDevice, pieces.Select(piece => piece.Obj), activeCamera);
    }

    private Node RouteOrderBar() => EditorShow(
        () => _routeOrder is not null,
        () => Sx.View(
            name: () => "Stage driving order bar",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: HierarchyWidth + 12,
                bottom: BottomPanelHeight + 10,
                zIndex: 5,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 8,
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 12,
                paddingRight: 12,
                backgroundColor: EditorPalette.Panel,
                borderColor: EditorPalette.Border,
                borderRadius: 6,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1
            ),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: EditorPalette.TextBlue),
                    text: () => $"Driving order: {_routeOrder?.Count ?? 0} picked, {MissingRouteCheckpoints()} checkpoints left"
                ),
                ActionButton(
                    "START FROM CURRENT",
                    () =>
                    {
                        if (ActiveTab is { } tab)
                            _routeOrder = StageRouteOrder.CurrentRoute(RoutePieces(tab));
                        Touch();
                    }
                ),
                ActionButton("UNDO LAST", UndoRoutePick),
                // Both close the bar, so the viewport would see the same press.
                ActionButton("APPLY", () => { _dismissedEditorOverlay = true; ApplyRouteOrder(); }),
                ActionButton("CANCEL", () => { _dismissedEditorOverlay = true; CancelPlacement(); })
            ]
        )
    );
}
