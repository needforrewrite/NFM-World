using NFMWorldLibrary.Rad;

namespace NFMWorld.UI;

public partial class ModelEditorPhase
{
    /// <summary>An axis seen almost end-on has no usable drag direction.</summary>
    private const float MinAxisForeshortening = 0.1f;

    internal static bool AttachmentSourceMatches(ModelEditorTab tab)
        => tab.Object is { } model
           && RadPolygonSource.AttachmentLines(tab.TextContent).Count == RadAttachment.Count(model.Rad);

    internal static RadAttachment? SelectedAttachment(ModelEditorTab tab)
        => tab is { EditMode: ModelEditorTab.EditModeEnum.Attachment, Object: { } model }
            ? RadAttachment.Get(model.Rad, tab.SelectedAttachmentIndex)
            : null;

    internal string? AddAttachment(RadAttachment attachment)
    {
        if (ActiveTab is not { } tab)
            return "No model open.";
        if (ApplyEditedText(
            tab,
            RadPolygonSource.AddAttachment(tab.TextContent, attachment),
            clearAlignBaseline: true
        ) is { } error)
            return error;

        // It was written behind every other one, so it is the last of its kind.
        var rad = tab.Object!.Rad;
        tab.SelectedAttachmentIndex = (attachment.Line is null ? rad.Atp.Length : RadAttachment.Count(rad)) - 1;
        _view?.Refresh();

        return null;
    }

    internal string? SetSelectedAttachment(RadAttachment attachment)
        => ActiveTab is { } tab && SelectedAttachment(tab) is not null
            ? AttachmentSourceMatches(tab)
                ? ApplyEditedText(
                    tab,
                    RadPolygonSource.SetAttachment(tab.TextContent, tab.SelectedAttachmentIndex, attachment),
                    clearAlignBaseline: true
                )
                : StaleSourceMessage
            : null;

    internal string? DeleteSelectedAttachment()
    {
        if (ActiveTab is not { } tab || SelectedAttachment(tab) is null)
            return null;
        if (!AttachmentSourceMatches(tab))
            return StaleSourceMessage;

        var index = tab.SelectedAttachmentIndex;
        tab.SelectedAttachmentIndex = -1;

        if (ApplyEditedText(
            tab,
            RadPolygonSource.DeleteAttachment(tab.TextContent, index),
            clearAlignBaseline: true
        ) is not { } error)
            return null;
        tab.SelectedAttachmentIndex = index;

        return error;
    }

    /// <summary>The model corner coordinate on one axis that is closest to a value.</summary>
    internal static float NearestVertexCoordinate(EditorObject model, int axis, float value)
    {
        var nearest = value;
        var distance = float.MaxValue;

        foreach (var poly in model.Mesh.Polys)

        foreach (var point in poly.Points)
        {
            var gap = Math.Abs(point[axis] - value);
            if (gap < distance)
                (nearest, distance) = (point[axis], gap);
        }

        return nearest;
    }

    private void UpdateAttachmentMarkers(ModelEditorTab tab)
    {
        if (_view is null)
            return;
        var markers = _view.AttachmentMarkers;
        markers.Clear();

        if (tab is not { EditMode: ModelEditorTab.EditModeEnum.Attachment, Object: { } model })
            return;

        var (viewProjection, width, height) = ScreenProjection();
        var world = model.MatrixWorld;

        // Pieces only snap to a line this far from their centre.
        var reach = model.Rad.MaxRadius;

        for (var i = 0; RadAttachment.Get(model.Rad, i) is { } attachment; i++)
        {
            if (attachment.Line is { } direction)
            {
                var along = (direction == AttachmentLineDirection.X ? Vector3.UnitX : Vector3.UnitZ) * reach;
                markers.Add(
                    ProjectSegment(
                        Vector3.Transform(attachment.Position - along, world),
                        Vector3.Transform(attachment.Position + along, world),
                        viewProjection,
                        width,
                        height
                    )
                );
            }
            else
                markers.Add(
                    ProjectToScreen(Vector3.Transform(attachment.Position, world), viewProjection, width, height) is { } at
                        ? (at, at)
                        : null
                );
        }

        _view.SyncAttachmentFields(tab);
    }

    /// <summary>The part of a segment inside the view. Large pieces reach behind the camera.</summary>
    private static (Vector2 From, Vector2 To)? ProjectSegment(
        Vector3 from,
        Vector3 to,
        Matrix viewProjection,
        int width,
        int height
    )
    {
        var a = Vector4.Transform(new Vector4(from, 1f), viewProjection);
        var b = Vector4.Transform(new Vector4(to, 1f), viewProjection);
        var (start, end) = (0f, 1f);

        if (!Clip(a.W - 0.01f, b.W - 0.01f)
            || !Clip(a.W + a.X, b.W + b.X)
            || !Clip(a.W - a.X, b.W - b.X)
            || !Clip(a.W + a.Y, b.W + b.Y)
            || !Clip(a.W - a.Y, b.W - b.Y))
            return null;

        return (Screen(Vector4.Lerp(a, b, start)), Screen(Vector4.Lerp(a, b, end)));

        bool Clip(float first, float last)
        {
            if (first < 0 && last < 0)
                return false;
            if (first < 0)
                start = Math.Max(start, first / (first - last));
            else if (last < 0)
                end = Math.Min(end, first / (first - last));

            return start <= end;
        }

        Vector2 Screen(Vector4 clip) => new(
            (clip.X / clip.W * 0.5f + 0.5f) * width,
            (0.5f - clip.Y / clip.W * 0.5f) * height
        );
    }
}
