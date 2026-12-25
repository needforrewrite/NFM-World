using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The inline problem view shown by F8 below the marker's line.</summary>
public sealed class MarkerZoneView : View
{
    public MarkerZoneView(Marker marker, int index, int total, EditorColors colors)
    {
        var color = marker.Severity.Color();
        IsFocusable = false;
        Styles = SxApi.Styles(
            flexDirection: FlexDirection.Column,
            gapRow: 2f,
            paddingLeft: 8f,
            paddingRight: 8f,
            paddingTop: 4f,
            paddingBottom: 4f,
            borderTop: 2f,
            borderBottom: 2f,
            borderColor: color,
            backgroundColor: colors.WidgetBackground
        );
        MousePressed = @event => @event.StopPropagation();

        var title = new Text
        {
            TextContent = $"{index + 1} of {total} problem{(total == 1 ? "" : "s")}",
            TextStyles = new TextStyles
            {
                ForegroundColor = color,
                FontSize = 12f,
            },
        };
        AddChild(title);

        var message = new Text
        {
            TextContent = marker.HoverText(),
            TextStyles = new TextStyles
            {
                ForegroundColor = colors.WidgetForeground,
                FontSize = 12f,
                BreakType = BreakType.Word,
                OverflowBehavior = OverflowBehavior.ContinueVertically,
            },
        };
        AddChild(message);
    }
}
