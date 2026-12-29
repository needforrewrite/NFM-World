using System.Globalization;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary.Rad;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;

namespace NFMWorld.UI.Routes;

public sealed partial class ModelEditorView
{
    private const float MaxAttachmentCoordinate = 1_000_000;

    private readonly Signal<string> _attachmentX = new("0");
    private readonly Signal<string> _attachmentZ = new("0");
    private (ModelEditorTab Tab, int Index, RadAttachment Value)? _attachmentFieldsFor;
    private RadAttachment _gizmoStartAttachment;

    /// <summary>
    /// Where the 3D pass last saw each attachment on screen, by index. Both ends of a point are the same, and null is
    /// out of view.
    /// </summary>
    internal List<(Vector2 From, Vector2 To)?> AttachmentMarkers { get; } = [];

    private bool AttachmentMode()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { Object: not null, EditMode: ModelEditorTab.EditModeEnum.Attachment };
    }

    private RadAttachment? SelectedAttachment()
    {
        _ = _revision.Value;

        return _phase.ActiveTab is { } tab ? ModelEditorPhase.SelectedAttachment(tab) : null;
    }

    private Node AttachmentControls() => Sx.Show(
        AttachmentMode,
        then: () => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        flexWrap: Wrap.Wrap,
                        gapColumn: 8,
                        gapRow: 8
                    ),
                    children:
                    [
                        AttachmentButton("ADD POINT", () => AddAttachment(new RadAttachment(null, 0, 0))),
                        AttachmentButton(
                            "ADD X LINE",
                            () => AddAttachment(new RadAttachment(AttachmentLineDirection.X, 0, 0))
                        ),
                        AttachmentButton(
                            "ADD Z LINE",
                            () => AddAttachment(new RadAttachment(AttachmentLineDirection.Z, 0, 0))
                        )
                    ]
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 8,
                        gapRow: 8
                    ),
                    children:
                    [
                        AttachmentField("X", _attachmentX, 0),
                        AttachmentField("Z", _attachmentZ, 2),
                        Sx.Show(
                            () => SelectedAttachment() is not null,
                            then: () => AttachmentButton("DELETE", DeleteSelection)
                        )
                    ]
                )
            ]
        )
    );

    private static Node AttachmentButton(string label, Action action)
        => Button.Create(() => label, action, size: ButtonSize.Sm, name: () => "Model attachment " + label);

    private Node AttachmentField(string label, Signal<string> field, int axis) => Sx.Show(
        () => SelectedAttachment()?.CanMove(axis) == true,
        then: () => FieldRow(
            () => label,
            10,
            [
                NumberField(
                    () => field.Value,
                    value =>
                    {
                        field.Value = value;
                        ApplyAttachmentFields();
                    },
                    width: 80
                )
            ],
            name: () => "Model attachment field " + label
        )
    );

    private void AddAttachment(RadAttachment attachment)
    {
        PushHistory(coalesce: false);
        if (_phase.AddAttachment(attachment) is { } error)
            ShowError("Attachment", error);
    }

    /// <summary>Deletes whatever the current edit mode has selected in the viewport.</summary>
    public void DeleteSelection()
    {
        if (!AttachmentMode())
        {
            DeleteSelectedPolygons();

            return;
        }

        if (SelectedAttachment() is null)
            return;
        PushHistory(coalesce: false);
        if (_phase.DeleteSelectedAttachment() is { } error)
            ShowError("Attachment", error);
    }

    private static bool TryReadAttachmentField(Signal<string> field, out float value)
        => float.TryParse(field.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           && Math.Abs(value) <= MaxAttachmentCoordinate;

    private void ApplyAttachmentFields()
    {
        // A number that is still being typed is not an error.
        if (SelectedAttachment() is { } current
            && TryReadAttachmentField(_attachmentX, out var x)
            && TryReadAttachmentField(_attachmentZ, out var z))
            MoveAttachment(current, current with { X = x, Z = z });
    }

    private void MoveAttachment(RadAttachment current, RadAttachment moved)
    {
        if (current == moved || _phase.ActiveTab is not { } tab || !ModelEditorPhase.AttachmentSourceMatches(tab))
            return;
        PushHistory(coalesce: true);
        _phase.SetSelectedAttachment(moved);
    }

    /// <summary>Shows the selected attachment in the fields, without rewriting what is being typed into them.</summary>
    internal void SyncAttachmentFields(ModelEditorTab tab)
    {
        if (ModelEditorPhase.SelectedAttachment(tab) is not { } attachment)
        {
            _attachmentFieldsFor = null;

            return;
        }

        var shown = (tab, tab.SelectedAttachmentIndex, attachment);

        if (_attachmentFieldsFor == shown)
            return;
        _attachmentFieldsFor = shown;
        Sync(_attachmentX, attachment.X);
        Sync(_attachmentZ, attachment.Z);

        static void Sync(Signal<string> field, float value)
        {
            if (!TryReadAttachmentField(field, out var typed) || Math.Abs(typed - value) > 0.001f)
                field.Value = RadAttachment.Format(value);
        }
    }

    /// <summary>The attachment under a window position, points before the lines they may lie on, or -1.</summary>
    internal int PickAttachment(int x, int y)
    {
        var mouse = new Vector2(x, y);
        var points = _phase.ActiveTab?.Object?.Rad.Atp.Length ?? 0;
        var picked = Nearest(0, points, 12f * UiScale);

        return picked >= 0 ? picked : Nearest(points, AttachmentMarkers.Count, 8f * UiScale);

        int Nearest(int from, int to, float distance)
        {
            var nearest = -1;

            for (var i = from; i < Math.Min(to, AttachmentMarkers.Count); i++)
            {
                if (AttachmentMarkers[i] is not { } marker)
                    continue;
                var span = marker.To - marker.From;
                var along = span == Vector2.Zero
                    ? 0
                    : Math.Clamp(Vector2.Dot(mouse - marker.From, span) / span.LengthSquared(), 0, 1);
                var gap = Vector2.Distance(mouse, marker.From + span * along);
                if (gap <= distance)
                    (nearest, distance) = (i, gap);
            }

            return nearest;
        }
    }

    private string AttachmentText(ModelEditorTab tab)
    {
        if (!ModelEditorPhase.AttachmentSourceMatches(tab))
            return ModelEditorPhase.StaleSourceMessage;

        var points = tab.Object!.Rad.Atp.Length;

        if (ModelEditorPhase.SelectedAttachment(tab) is not { } attachment)
            return $"{points} points, {RadAttachment.Count(tab.Object.Rad) - points} lines.\n"
                   + "Click one in the 3D view to select it. Stage pieces snap together at these.";

        var title = attachment.Line is { } direction
            ? $"[ {direction} line {tab.SelectedAttachmentIndex - points + 1} selected ]"
            : $"[ Point {tab.SelectedAttachmentIndex + 1} of {points} selected ]";

        return title + "\nDrag arrows to move. Ctrl: snap to the model's corners. Shift: steps of 10.";
    }

    private void UpdateAttachmentDrag(Vector2 position, bool ctrl, bool shift)
    {
        if (_gizmoAxis < 0
            || _gizmoAxisVector == Vector2.Zero
            || _phase.ActiveTab is not { Object: { } model }
            || SelectedAttachment() is not { } current)
            return;

        var delta = Vector2.Dot(position - _gizmoDragStart, _gizmoAxisVector) / _gizmoAxisVector.LengthSquared();
        var start = _gizmoAxis == 0 ? _gizmoStartAttachment.X : _gizmoStartAttachment.Z;
        var value = Math.Clamp(
            ctrl ? ModelEditorPhase.NearestVertexCoordinate(model, _gizmoAxis, start + delta)
            : start + (shift ? MathF.Round(delta / 10) * 10 : MathF.Round(delta)),
            -MaxAttachmentCoordinate,
            MaxAttachmentCoordinate
        );

        MoveAttachment(
            current,
            _gizmoAxis == 0 ? _gizmoStartAttachment with { X = value } : _gizmoStartAttachment with { Z = value }
        );
    }

    private void DrawAttachments()
    {
        if (AttachmentMarkers.Count == 0 || _phase.ActiveTab is not { } tab)
            return;

        var points = tab.Object?.Rad.Atp.Length ?? 0;
        G.SaveState();

        for (var i = AttachmentMarkers.Count - 1; i >= 0; i--)
        {
            if (AttachmentMarkers[i] is not { } marker)
                continue;

            var color = i == tab.SelectedAttachmentIndex ? new Color(255, 220, 60) : new Color(70, 225, 255);

            if (i >= points)
            {
                G.SetStrokeWidth(3f * UiScale);
                G.SetColor(color);
                G.DrawLine((int)marker.From.X, (int)marker.From.Y, (int)marker.To.X, (int)marker.To.Y);

                continue;
            }

            Diamond(marker.From, 9f * UiScale, new Color(20, 25, 35));
            Diamond(marker.From, 7f * UiScale, color);
        }

        G.RestoreState();

        static void Diamond(Vector2 center, float radius, Color color)
        {
            var (x, y, r) = ((int)MathF.Round(center.X), (int)MathF.Round(center.Y), (int)MathF.Round(radius));
            G.SetColor(color);
            G.FillPolygon([x, x + r, x, x - r], [y - r, y, y + r, y], 4);
        }
    }
}
