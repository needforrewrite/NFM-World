using Maxine.Extensions;
using NFMWorldLibrary;

namespace NFMWorld.UI;

public partial class StageEditorPhase
{
    private (Vector2 Mouse, Vector3 Pan)? _middlePan;

    private void FrameSelection()
    {
        if (ActiveTab is not { } tab)
            return;

        if (tab.SelectedPieceIds.Count == 0 && SelectedTriggerPosition() is { } trigger)
        {
            FrameSphere(tab, new Vector3(trigger.X, trigger.Y, trigger.Z), 1000);

            return;
        }

        var pieces = tab.ScenePieces
            .Where(piece => tab.SelectedPieceIds.Count == 0 || tab.SelectedPieceIds.Contains(piece.Id))
            .ToArray();
        if (pieces.Length > 0)
            FramePieces(tab, pieces);
    }

    private void GoToStartLine()
    {
        if (ActiveTab is { } tab)
            FrameStartingGrid(tab);
    }

    private void GoToLastCheckpoint()
    {
        if (ActiveTab is not { } tab)
            return;

        if (PieceGroupsInSaveOrder(tab).SelectMany(group => group.Pieces)
            .LastOrDefault(piece => piece.PiecePlacement.Type == PiecePlacementType.CheckPoint) is { } checkpoint)
            FramePieces(tab, [checkpoint]);
        else
            GameSparker.MessageWindow.ShowMessage("No checkpoints", "This stage has no checkpoints yet.");
    }

    private void FramePieces(StageEditorTab tab, StagePieceInstance[] pieces)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var piece in pieces)
        {
            min = Vector3.Min(min, (Vector3)piece.Position);
            max = Vector3.Max(max, (Vector3)piece.Position);
        }

        var center = (min + max) / 2;
        FrameSphere(
            tab,
            center,
            pieces.Max(
                piece => Vector3.Distance((Vector3)piece.Position, center) + piece.Rad.MaxRadius * piece.PiecePlacement.Scale
            )
        );
    }

    private void FrameSphere(StageEditorTab tab, Vector3 center, float radius)
    {
        var distance = radius * 2.2f;

        // Seen from above a stage fills its whole circle, so it has to fit between the panels.
        if (tab.ViewMode == StageEditorTab.ViewModeEnum.TopDown)
        {
            SyncViewportBounds();
            if (_viewportMax.Y > _viewportMin.Y)
                distance *= GameSparker.Game.Window.Height / (_viewportMax.Y - _viewportMin.Y);
        }

        FrameView(tab, center, MathF.Max(1500f, distance));
    }

    private bool PanTopDown(int x, int y)
    {
        if (_middlePan is not { } pan || ActiveTab is not { ViewMode: StageEditorTab.ViewModeEnum.TopDown } tab)
            return false;

        var unitsPerPixel = 2 * tab.TopDownHeight * MathF.Tan(perspectiveCamera.Fov * MathF.PI / 360f)
                            / GameSparker.Game.Window.Height;
        tab.TopDownPanPosition = pan.Pan
                                 + new Vector3((pan.Mouse.X - x) * unitsPerPixel, 0, (y - pan.Mouse.Y) * unitsPerPixel);
        UpdateCameraPosition();

        return true;
    }
}
