using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private static readonly (AiNodeKind? Kind, string Label)[] AiTags =
    [
        (null, "None"),
        (AiNodeKind.Road, "Road (p)"),
        (AiNodeKind.Turn, "Turn (pt)"),
        (AiNodeKind.Ramp, "Ramp (pr)"),
        (AiNodeKind.Halfpipe, "Halfpipe (ph)"),
        (AiNodeKind.FixRoadStart, "Fix road start (po)")
    ];

    private static readonly string[] AiTagLabels = AiTags.Select(tag => tag.Label).ToArray();
    private static readonly Color RouteColor = new(80, 220, 255);
    private static readonly Color TurnColor = new(255, 230, 115);
    private static readonly Color RampColor = new(100, 145, 255);
    private static readonly Color HalfpipeColor = new(255, 151, 196);
    private static readonly Color CheckpointColor = new(142, 255, 96);
    private static readonly Color RepairColor = new(255, 170, 61);
    private static readonly Color SequenceColor = new(235, 155, 255);
    private static readonly Color MarkerColor = new(255, 99, 99);

    private readonly List<PositionColorVertex> _aiPathVertices = [];
    private bool _showAiPaths;

    private Node AiTagInspector(StagePieceInstance piece) => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
        children:
        [
            EditorText(
                style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 110)),
                text: () => "AI tag"
            ),
            EditorShow(
                () => piece.PiecePlacement.Type == PiecePlacementType.FixHoop,
                () => Controls.Dropdown(
                    options: () => ["None", "Special fix hoop (s)"],
                    value: Observe(() => piece.PiecePlacement.IsSpecial ? 1 : 0),
                    onSelect: index => UpdateInspectedAiTag(piece, piece.PiecePlacement with { IsSpecial = index == 1 }),
                    width: 210,
                    compact: true,
                    compactOptions: true
                ),
                () => EditorShow(
                    () => FindAiTag(piece) < 0,
                    () => EditorText(text: () => $"{piece.PiecePlacement.NodeKind} (existing tag)"),
                    () => Controls.Dropdown(
                        options: () => AiTagLabels,
                        value: Observe(() => FindAiTag(piece)),
                        onSelect: index => UpdateInspectedAiTag(
                            piece,
                            piece.PiecePlacement with { NodeKind = AiTags[index].Kind }
                        ),
                        width: 210,
                        compact: true,
                        compactOptions: true
                    )
                )
            )
        ]
    );

    private static int FindAiTag(StagePieceInstance piece) => Array.FindIndex(
        AiTags,
        tag => tag.Kind == piece.PiecePlacement.NodeKind
    );

    private static bool CanEditAiTag(StagePieceInstance piece)
        => piece.PiecePlacement.Type is PiecePlacementType.FixHoop or PiecePlacementType.CollisionObject;

    private void UpdateInspectedAiTag(StagePieceInstance piece, PiecePlacement placement)
    {
        EditPieceProperties(
            piece,
            current =>
            {
                if (current.Type != placement.Type)
                    return current;
                if (current.Type == PiecePlacementType.FixHoop)
                    return current with { IsSpecial = placement.IsSpecial };

                return current.NodeKind == placement.NodeKind ? current
                : current with { NodeKind = placement.NodeKind, LegacyModel = false };
            }
        );
    }

    private static Node AiPathLegend() => Sx.View(
        style: () => Sx.Styles(
            position: Position.Absolute,
            left: 12,
            top: 26,
            gapRow: 4,
            paddingLeft: 5,
            paddingRight: 5,
            paddingTop: 5,
            paddingBottom: 5,
            flexDirection: FlexDirection.Column,
            pointerEvents: false,
            backgroundColor: new Color(8, 16, 32, 215)
        ),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(gapColumn: 8, pointerEvents: false),
                children:
            [
                AiPathLegendItem("Route", RouteColor), AiPathLegendItem("Checkpoint", CheckpointColor),
                AiPathLegendItem("Repair", RepairColor), AiPathLegendItem("Sequence", SequenceColor)
            ]
            ),
            Sx.View(
                style: () => Sx.Styles(gapColumn: 8, pointerEvents: false),
                children:
            [
                AiPathLegendItem("Turn", TurnColor), AiPathLegendItem("Ramp", RampColor),
                AiPathLegendItem("Halfpipe", HalfpipeColor), AiPathLegendItem("Avoid / Reset", MarkerColor)
            ]
            )
        ]
    );

    private static Node AiPathLegendItem(string label, Color color) => Sx.Text(
        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: color),
        text: () => label
    );

    private void RenderAiPaths(ICommandBuffer cb, StageEditorTab tab)
    {
        _aiPathVertices.Clear();
        Vector3? lastRoute = null, lastRepair = null;
        var inSequence = false;

        foreach (var (_, pieces) in PieceGroupsInSaveOrder(tab))
        {
            foreach (var piece in pieces)
            {
                var placement = piece.PiecePlacement;
                var kind = placement.Type switch
                {
                    PiecePlacementType.CheckPoint => AiNodeKind.CheckPoint,
                    PiecePlacementType.FixHoop => AiNodeKind.FixHoop,
                    _ => placement.NodeKind
                };

                if (kind is null)
                    continue;

                var point = (Vector3)piece.Position - new Vector3(0, 100, 0);

                if (kind is AiNodeKind.Avoid or AiNodeKind.Reset)
                {
                    AddAiMarker(point, MarkerColor);

                    continue;
                }

                if (kind is AiNodeKind.FixRoadStart or AiNodeKind.FixRoadEnd or AiNodeKind.FixHoop || lastRepair.HasValue)
                {
                    AddAiMarker(point, RepairColor);
                    if (lastRepair is { } approach)
                        AddAiArrow(approach, point, RepairColor);
                    lastRepair = kind switch
                    {
                        AiNodeKind.FixRoadStart when lastRepair is null => point,
                        AiNodeKind.FixRoadStart or AiNodeKind.FixRoadEnd or AiNodeKind.FixHoop => null,
                        _ => point
                    };

                    continue;
                }

                if (kind == AiNodeKind.SequenceStart)
                    inSequence = true;
                var color = inSequence ? SequenceColor : RouteColor;
                AddAiMarker(point, kind switch
                {
                    AiNodeKind.CheckPoint => CheckpointColor,
                    AiNodeKind.Turn => TurnColor,
                    AiNodeKind.Ramp => RampColor,
                    AiNodeKind.Halfpipe => HalfpipeColor,
                    AiNodeKind.FixRamp => RepairColor,
                    _ => color
                });
                if (lastRoute is { } previous)
                    AddAiArrow(previous, point, color);
                lastRoute = point;
                if (kind == AiNodeKind.SequenceEnd)
                    inSequence = false;
            }
        }

        Debug.DrawLines(
            cb,
            _graphicsDevice,
            CollectionsMarshal.AsSpan(_aiPathVertices),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }

    private void AddAiMarker(Vector3 point, Color color)
    {
        const float radius = 150;
        var x = new Vector3(radius, 0, 0);
        var z = new Vector3(0, 0, radius);
        AddAiLine(point - x, point + x, color);
        AddAiLine(point - z, point + z, color);
    }

    private void AddAiArrow(Vector3 start, Vector3 end, Color color)
    {
        AddAiLine(start, end, color);
        var horizontal = end - start;
        horizontal.Y = 0;
        var length = horizontal.Length();

        if (length < 1)
            return;

        var forward = horizontal / length * MathF.Min(250, length * 0.22f);
        var side = new Vector3(forward.Z, 0, -forward.X) * 0.55f;
        var tip = Vector3.Lerp(start, end, 0.72f);
        AddAiLine(tip - forward + side, tip, color);
        AddAiLine(tip - forward - side, tip, color);
    }

    private void AddAiLine(Vector3 start, Vector3 end, Color color)
    {
        _aiPathVertices.Add(new(start, color));
        _aiPathVertices.Add(new(end, color));
    }
}
