using System.Globalization;
using NFMWorld.Audio;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Platform.SDL3;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

/// <summary>AI camp spots: a waiting place plus the area whose crossing springs it.</summary>
public partial class StageEditorPhase
{
    private const float CampMarkerRadius = 600f;
    private const float CampMarkerHeight = 900f;
    private const int DefaultCampAreaRadius = 6000;
    private static readonly Color CampColor = new(1f, 0.62f, 0.2f, 1f);
    private static readonly Color CampSelectedColor = new(0.35f, 0.9f, 1f, 1f);

    private EditorCampSpot? SelectedCampSpot()
    {
        _ = _uiRevision.Value;

        return ActiveTab?.ActiveCampSpot;
    }

    /// <summary>Where the gizmo of the selected death zone or camp spot sits.</summary>
    private (int X, int Y, int Z)? SelectedTriggerPosition()
    {
        if (SelectedDeathZone() is { } zone)
            return (zone.X, zone.Y, zone.Z);

        if (ActiveTab is not { ActiveCampSpot.Spot: var spot } tab)
            return null;

        return tab.CampAreaSelected ? (spot.AreaX, World.Ground, spot.AreaZ) : (spot.X, World.Ground, spot.Z);
    }

    private void MoveSelectedTrigger((int X, int Y, int Z) to)
    {
        if (SelectedDeathZone() is { } zone)
            (zone.X, zone.Y, zone.Z) = to;
        else if (ActiveTab is { ActiveCampSpot: { } camp } tab)
            camp.Spot = tab.CampAreaSelected
                ? camp.Spot with { AreaX = to.X, AreaZ = to.Z }
                : camp.Spot with { X = to.X, Z = to.Z };

        SyncTriggers();
    }

    private void PlaceCampSpot(StageEditorTab tab, SpecialPlacementKind kind, int x, int z)
    {
        PushUndoSnapshot();

        if (kind == SpecialPlacementKind.CampArea && tab.ActiveCampSpot is { } placed)
        {
            placed.Spot = placed.Spot with { AreaX = x, AreaZ = z };
            tab.SelectCampSpot(placed);
            _pendingSpecialPlacement = SpecialPlacementKind.None;
        }
        else
        {
            // Continues the last tour: the same driver's next stop.
            var last = tab.CampSpots.LastOrDefault()?.Spot;
            var camp = new EditorCampSpot(
                new CampSpot(last?.Id ?? "camp", last?.Checkpoint + 1 ?? 0, x, z, x, z, last?.AreaRadius ?? DefaultCampAreaRadius)
            );
            tab.CampSpots.Add(camp);
            tab.SelectCampSpot(camp);
            _pendingSpecialPlacement = SpecialPlacementKind.CampArea;
        }

        SyncTriggers();
    }

    private void DeleteCampSpot(EditorCampSpot camp)
    {
        if (ActiveTab is not { } tab)
            return;

        PushUndoSnapshot();
        tab.CampSpots.Remove(camp);
        tab.ActiveDeathZoneId = -1;
        if (_pendingSpecialPlacement == SpecialPlacementKind.CampArea)
            _pendingSpecialPlacement = SpecialPlacementKind.None;
        SyncTriggers();
    }

    private bool PickCampSpot(StageEditorTab tab, int screenX, int screenY)
    {
        if (tab.CampSpots.Count == 0)
            return false;

        var (origin, direction) = GetPickRay(screenX, screenY);

        if (Math.Abs(direction.Y) < 0.0001f)
            return false;

        var distance = (World.Ground - origin.Y) / direction.Y;

        if (distance <= 0)
            return false;

        var hit = origin + direction * distance;

        foreach (var camp in tab.CampSpots)
        {
            var area = Within(camp.Spot.AreaX, camp.Spot.AreaZ);

            if (!area && !Within(camp.Spot.X, camp.Spot.Z))
                continue;

            tab.SelectCampSpot(camp, area && !Within(camp.Spot.X, camp.Spot.Z));

            return true;
        }

        return false;

        bool Within(int x, int z)
            => (hit.X - x) * (hit.X - x) + (hit.Z - z) * (hit.Z - z) <= CampMarkerRadius * CampMarkerRadius;
    }

    private void RenderCampSpots(NFMWorld.Graphics.ICommandBuffer cb, StageEditorTab tab)
    {
        foreach (var camp in tab.CampSpots)
        {
            var color = ReferenceEquals(camp, tab.ActiveCampSpot) ? CampSelectedColor : CampColor;
            var spot = camp.Spot;
            RenderCylinderOutline(cb, new Vector3(spot.X, World.Ground, spot.Z), CampMarkerRadius, CampMarkerHeight, color);

            // The spot being placed follows the cursor's area instead.
            if (_pendingSpecialPlacement != SpecialPlacementKind.CampArea || !ReferenceEquals(camp, tab.ActiveCampSpot))
                RenderCampArea(cb, spot, color);
        }
    }

    /// <summary>The area, a small handle at its centre and a line back to the waiting place.</summary>
    private void RenderCampArea(NFMWorld.Graphics.ICommandBuffer cb, CampSpot spot, Color color)
    {
        var center = new Vector3(spot.AreaX, World.Ground, spot.AreaZ);
        RenderCylinderOutline(cb, center, spot.AreaRadius, 150f, color);
        RenderCylinderOutline(cb, center, CampMarkerRadius / 2, 150f, color);
        Debug.DrawLines(
            cb,
            GameSparker.GraphicsDevice,
            [new PositionColorVertex(new Vector3(spot.X, World.Ground, spot.Z), color), new PositionColorVertex(center, color)],
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }

    private Node CampSpotInspector(EditorCampSpot camp)
    {
        void Set(CampSpot spot)
        {
            BeginInspectorEdit();
            camp.Spot = spot;
            SyncTriggers();
        }

        var heading = () => Sx.TextStyles(fontSize: 12, fontStyle: FontStyle.Bold, foregroundColor: new Color(255, 190, 120));
        var hint = () => Sx.TextStyles(fontSize: 9, foregroundColor: new Color(255, 255, 255, 120));

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
            children:
            [
                EditorText(style: heading, text: () => "AI CAMP SPOT"),
                FieldRow(
                    () => "ID",
                    60,
                    [
                        Field(
                            value: Observe(() => camp.Spot.Id),
                            onChange: text =>
                            {
                                if (CampSpot.CleanId(text) is { Length: > 0 } id)
                                    Set(camp.Spot with { Id = id });
                            },
                            minWidth: 0,
                            style: () => Sx.Styles(flexGrow: 1, width: 0)
                        )
                    ],
                    labelStyle: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 130)),
                    name: () => "Inspector field ID"
                ),
                EditorText(style: hint, text: () => "Chosen per opponent in the campaign editor."),
                EditorText(style: hint, text: () => "Spots with the same ID form one tour."),
                NumberField(
                    "Gate",
                    () => camp.Spot.Checkpoint,
                    value => Set(
                        camp.Spot with
                    {
                        Checkpoint = Math.Max((int)value, 0)
                    }
                    )
                ),
                EditorText(style: hint, text: () => CampGateText(camp.Spot.Checkpoint)),
                EditorText(style: heading, text: () => "WAITS AT"),
                NumberField("X", () => camp.Spot.X, value => Set(camp.Spot with { X = (int)value })),
                NumberField("Z", () => camp.Spot.Z, value => Set(camp.Spot with { Z = (int)value })),
                EditorText(style: heading, text: () => "LEAVES WHEN THE PLAYER ENTERS"),
                NumberField("Area X", () => camp.Spot.AreaX, value => Set(camp.Spot with { AreaX = (int)value })),
                NumberField("Area Z", () => camp.Spot.AreaZ, value => Set(camp.Spot with { AreaZ = (int)value })),
                NumberField(
                    "Radius",
                    () => camp.Spot.AreaRadius,
                    value => Set(
                        camp.Spot with
                    {
                        AreaRadius = Math.Max((int)value, 0)
                    }
                    )
                ),
                ActionButton("DELETE CAMP SPOT", () => DeleteCampSpot(camp))
            ]
        );
    }

    /// <summary>The total gate count in terms of laps.</summary>
    private string CampGateText(int crossed)
    {
        _ = _uiRevision.Value;

        if (crossed == 0)
            return "Used from the start until the player's first gate.";

        var gates = ActiveTab?.ScenePieces.Count(piece => piece.PiecePlacement.Type == PiecePlacementType.CheckPoint) ?? 0;

        return gates == 0
            ? $"Used after the player's gate {crossed}."
            : $"Used after the player's gate {(crossed - 1) % gates + 1} of lap {(crossed - 1) / gates + 1}.";
    }
}
