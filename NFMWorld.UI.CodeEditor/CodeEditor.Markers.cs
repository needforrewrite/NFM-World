namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private (MarkerZoneView View, WidgetId Id)? _markerZone;

    /// <summary>Moves to the next or previous marker and shows it below its line (F8).</summary>
    private void GoToMarker(bool next)
    {
        var markers = _model.Markers();

        if (markers.Count == 0)
        {
            CloseMarkerZone();

            return;
        }

        var head = _cursors.Primary.Position;
        var index = -1;

        if (next)
        {
            for (var i = 0; i < markers.Count; i++)
            {
                if (markers[i].Range.Start > head)
                {
                    index = i;

                    break;
                }
            }
        }
        else
        {
            for (var i = markers.Count - 1; i >= 0; i--)
            {
                if (markers[i].Range.Start < head)
                {
                    index = i;

                    break;
                }
            }
        }

        if (index < 0)
            index = next ? 0 : markers.Count - 1;
        var marker = markers[index];
        CloseMarkerZone();
        SetSelections([Selection.Collapsed(marker.Range.Start)]);
        var lines = 1f + MathF.Ceiling(marker.HoverText().Length / 80f);
        var view = new MarkerZoneView(marker, index, markers.Count, _theme.Colors);
        var id = AddViewZone(new ViewZone
        {
            AfterLine = marker.Range.Start.Row + 1,
            Height = ZoneHeight.Lines(lines + 0.5f),
            View = view,
        });
        _markerZone = (view, id);
    }

    /// <summary>Closes the marker zone; returns whether one was open.</summary>
    private bool CloseMarkerZone()
    {
        if (_markerZone is not { } zone)
            return false;
        _markerZone = null;
        RemoveWidget(zone.Id);

        return true;
    }
}
