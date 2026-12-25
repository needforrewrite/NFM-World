using NFMWorld.Reactor.Sx;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The hover card: provider and marker messages rendered as markdown.</summary>
public sealed class HoverWidget : View
{
    public HoverWidget(IReadOnlyList<MarkdownString> contents, MarkdownStyle style, EditorTheme theme)
    {
        var colors = theme.Colors;
        IsFocusable = false;
        Styles = SxApi.Styles(
            maxWidth: 500f,
            maxHeight: 250f,
            overflow: Overflow.Scroll,
            paddingTop: 6f,
            paddingBottom: 6f,
            paddingLeft: 6f,
            paddingRight: 6f,
            flexDirection: FlexDirection.Column,
            gapRow: 6f,
            backgroundColor: colors.WidgetBackground,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: colors.WidgetBorder
        );
        MousePressed = @event => @event.StopPropagation();

        for (var i = 0; i < contents.Count; i++)
        {
            if (i > 0)
            {
                var divider = new View();
                divider.Styles = SxApi.Styles(height: 1f, backgroundColor: colors.WidgetBorder);
                AddChild(divider);
            }

            AddChild(new MarkdownView(contents[i].Text, style));
        }
    }
}
