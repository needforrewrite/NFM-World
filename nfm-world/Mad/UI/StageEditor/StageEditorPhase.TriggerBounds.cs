using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorldLibrary;
using NFMWorldLibrary.Util;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private Node TriggerBoundsInspector(StagePieceInstance piece)
    {
        StageTriggerBounds Bounds() => piece.PiecePlacement.CustomTriggerBounds ?? piece.PiecePlacement.DefaultTriggerBounds;

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
            children:
            [
                EditorText(
                    style: () => Sx.TextStyles(fontSize: 10, foregroundColor: new Color(255, 255, 255, 130)),
                    text: () => "Trigger bounds"
                ),
                NumberField("Width", () => Bounds().Width, value => SetBounds(Bounds() with { Width = value })),
                NumberField("Height", () => Bounds().Height, value => SetBounds(Bounds() with { Height = value })),
                NumberField("Depth", () => Bounds().Depth, value => SetBounds(Bounds() with { Depth = value })),
                NumberField("Offset X", () => Bounds().OffsetX, value => SetBounds(Bounds() with { OffsetX = value })),
                NumberField("Offset Y", () => Bounds().OffsetY, value => SetBounds(Bounds() with { OffsetY = value })),
                NumberField("Offset Z", () => Bounds().OffsetZ, value => SetBounds(Bounds() with { OffsetZ = value })),
                EditorShow(
                    () => piece.PiecePlacement.CustomTriggerBounds.HasValue,
                    () => ActionButton("RESET TRIGGER BOUNDS", () => SetBounds(null))
                )
            ]
        );

        void SetBounds(StageTriggerBounds? bounds)
        {
            if (bounds == piece.PiecePlacement.DefaultTriggerBounds)
                bounds = null;

            if (ActiveTab is not { } tab
                || !ReferenceEquals(SelectedPiece(), piece)
                || !piece.PiecePlacement.HasTrigger
                || bounds is { IsValid: false }
                || bounds == piece.PiecePlacement.TriggerBounds)
                return;

            if (bounds.HasValue)
                BeginInspectorEdit();
            else
                PushUndoSnapshot();

            piece.PiecePlacement = piece.PiecePlacement with { TriggerBounds = bounds };
            tab.HasUnsavedChanges = true;
            Touch();
        }
    }

    private void RenderTriggerBounds(ICommandBuffer cb, PiecePlacement piece)
    {
        var bounds = piece.CustomTriggerBounds ?? piece.DefaultTriggerBounds;
        var half = bounds.HalfSize;
        var isFixHoop = piece.Type == PiecePlacementType.FixHoop;
        var rotation = isFixHoop
            ? Matrix.CreateFromEuler((Euler)piece.Rotation)
            : Matrix.CreateRotationY(-(float)piece.Rotation.Yaw.Radians);
        var world = Matrix.CreateTranslation(bounds.Offset) * rotation * Matrix.CreateTranslation((Vector3)piece.Position);
        var color = isFixHoop ? RepairColor : new Color(70, 165, 255);
        const int segments = 32;
        Span<PositionColorVertex> vertices = stackalloc PositionColorVertex[segments * 4 + 8];
        int cursor = 0;

        if (isFixHoop)
        {
            var depth = new Vector3(0, 0, bounds.Depth);

            for (var i = 0; i < segments; i++)
            {
                var start = RimPoint(i);
                var end = RimPoint(i + 1);
                vertices[cursor++] = new(start, color);
                vertices[cursor++] = new(end, color);
                vertices[cursor++] = new(start + depth, color);
                vertices[cursor++] = new(end + depth, color);

                if (i % (segments / 4) == 0)
                {
                    vertices[cursor++] = new(start, color);
                    vertices[cursor++] = new(start + depth, color);
                }
            }
        }
        else
        {
            Debug.AddWireBoxEdges(vertices, ref cursor, -half, half, color);
        }

        Debug.DrawLines(cb, _graphicsDevice, vertices[..cursor], world, activeCamera.ViewMatrix, activeCamera.ProjectionMatrix);

        Vector3 RimPoint(int segment)
        {
            var (sin, cos) = MathF.SinCos(segment * MathF.Tau / segments);

            return new Vector3(cos * half.X, sin * half.Y, -half.Z);
        }
    }
}
