using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>One row of the suggest list: the item and the ranges of its label that matched.</summary>
public sealed record SuggestRow(CompletionItem Item, IReadOnlyList<OffsetRange> Highlights);

/// <summary>What the suggest widget shows; rebuilt from the session on each change.</summary>
public sealed class SuggestWidgetState(IReadOnlyList<SuggestRow> rows, int selected)
{
    public IReadOnlyList<SuggestRow> Rows { get; } = rows;
    public int Selected { get; } = selected;
}

/// <summary>The completion list, shown below or above the cursor while suggestions are open.</summary>
public sealed class SuggestWidget : View
{
    private const int MaxVisible = 12;
    internal const int PageSize = MaxVisible - 1;

    private readonly CodeEditor _editor;
    private readonly MarkdownStyle _style;
    private readonly EditorTheme _theme;
    private readonly float _lineHeight;
    private SuggestWidgetState _state;
    private int _scroll;

    public SuggestWidget(
        CodeEditor editor,
        SuggestWidgetState state,
        MarkdownStyle style,
        EditorTheme theme,
        float lineHeight
    )
    {
        _editor = editor;
        _style = style;
        _theme = theme;
        _lineHeight = lineHeight;
        _state = state;
        IsFocusable = false;
        Styles = SxApi.Styles(
            width: 430f,
            flexDirection: FlexDirection.Column,
            backgroundColor: theme.Colors.WidgetBackground,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: theme.Colors.WidgetBorder
        );
        MousePressed = @event => @event.StopPropagation();
        KeepSelectedVisible();
        Rebuild();
    }

    public void SetState(SuggestWidgetState state)
    {
        _state = state;
        KeepSelectedVisible();
        Rebuild();
    }

    private void KeepSelectedVisible()
    {
        var selected = _state.Selected;
        if (selected < _scroll)
            _scroll = selected;
        else if (selected >= _scroll + MaxVisible)
            _scroll = selected + 1 - MaxVisible;
        _scroll = Math.Min(_scroll, Math.Max(_state.Rows.Count - MaxVisible, 0));
    }

    private sealed record KindIcon(string Glyph, Color Color);

    private static KindIcon IconFor(CompletionItemKind kind)
    {
        var purple = new Color(0xb1, 0x80, 0xd7);
        var blue = new Color(0x75, 0xbe, 0xff);
        var orange = new Color(0xee, 0x9d, 0x28);
        var gray = new Color(0xc5, 0xc5, 0xc5);

        return kind switch
        {
            CompletionItemKind.Method or CompletionItemKind.Function or CompletionItemKind.Constructor
                => new("ƒ", purple),
            CompletionItemKind.Field or CompletionItemKind.Variable or CompletionItemKind.Property
                or CompletionItemKind.Value or CompletionItemKind.Reference or CompletionItemKind.TypeParameter
                => new("𝑥", blue),
            CompletionItemKind.Class or CompletionItemKind.Struct or CompletionItemKind.Interface
                or CompletionItemKind.Enum or CompletionItemKind.Module
                => new("◆", orange),
            CompletionItemKind.EnumMember or CompletionItemKind.Constant => new("π", blue),
            // Symbol-font glyphs are wider than the icon column and overlap the label.
            CompletionItemKind.Keyword or CompletionItemKind.Operator => new("kw", gray),
            CompletionItemKind.Snippet => new("{}", gray),
            CompletionItemKind.File or CompletionItemKind.Folder => new("▤", gray),
            _ => new("ab", gray),
        };
    }

    private void Rebuild()
    {
        while (Children.Count > 0)
            RemoveAt(0);
        var colors = _theme.Colors;
        var matchColor = new Color(0x2a, 0xaa, 0xff);
        var selectedBackground = new Color(0x04, 0x39, 0x5e);
        var rowHeight = _lineHeight + 2f;

        var list = new View();
        list.Styles = SxApi.Styles(flexDirection: FlexDirection.Column);
        var end = Math.Min(_scroll + MaxVisible, _state.Rows.Count);

        for (var ix = _scroll; ix < end; ix++)
        {
            var row = _state.Rows[ix];
            var selected = ix == _state.Selected;
            var icon = IconFor(row.Item.Kind);

            var rowView = new View();
            rowView.Styles = SxApi.Styles(
                height: rowHeight,
                paddingLeft: 4f,
                paddingRight: 4f,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 6f,
                backgroundColor: selected ? selectedBackground : null
            );
            var index = ix;
            rowView.MousePressed = @event =>
            {
                @event.StopPropagation();
                _editor.SelectSuggestion(index);
                _editor.AcceptSuggestion();
            };

            var iconText = new Text
            {
                TextContent = icon.Glyph,
                TextStyles = new TextStyles
                {
                    ForegroundColor = icon.Color,
                    FontFamily = _style.CodeFont,
                    FontSize = _style.FontSize,
                },
                Styles = SxApi.Styles(width: 16f),
            };
            rowView.AddChild(iconText);

            var label = new View();
            label.Styles = SxApi.Styles(flexDirection: FlexDirection.Row, flexGrow: 1f, minWidth: 0f);
            AppendLabel(label, row.Item.Label, row.Highlights, matchColor, colors.WidgetForeground);
            rowView.AddChild(label);

            if (selected && row.Item.Detail is { } detail)
            {
                rowView.AddChild(new Text
                {
                    TextContent = detail,
                    TextStyles = new TextStyles
                    {
                        ForegroundColor = WithAlpha(colors.WidgetForeground, 0.6f),
                        FontFamily = _style.CodeFont,
                        FontSize = _style.FontSize,
                        BreakType = BreakType.None,
                        OverflowBehavior = OverflowBehavior.Stretch,
                    },
                });
            }

            list.AddChild(rowView);
        }

        AddChild(list);

        if (_state.Selected >= 0
            && _state.Selected < _state.Rows.Count
            && _state.Rows[_state.Selected].Item.Documentation is { } docs)
        {
            var docsView = new View();
            docsView.Styles = SxApi.Styles(
                flexDirection: FlexDirection.Column,
                borderTop: 1,
                borderColor: colors.WidgetBorder,
                paddingTop: 6f,
                paddingBottom: 6f,
                paddingLeft: 6f,
                paddingRight: 6f,
                maxHeight: 160f,
                overflow: Overflow.Hidden
            );
            docsView.AddChild(new MarkdownView(docs.Text, _style));
            AddChild(docsView);
        }
    }

    private static Color WithAlpha(Color color, float alpha) =>
        new(color.R, color.G, color.B, (byte)Math.Clamp(MathF.Round(color.A * alpha), 0, 255));

    private void AppendLabel(
        View parent,
        string label,
        IReadOnlyList<OffsetRange> highlights,
        Color matchColor,
        Color foreground
    )
    {
        void AddSpan(string text, Color color, FontStyle style)
        {
            if (text.Length == 0)
                return;
            parent.AddChild(new Text
            {
                TextContent = text,
                TextStyles = new TextStyles
                {
                    ForegroundColor = color,
                    FontFamily = _style.CodeFont,
                    FontSize = _style.FontSize,
                    FontStyle = style,
                    BreakType = BreakType.None,
                    OverflowBehavior = OverflowBehavior.Stretch,
                },
            });
        }

        var ranges = highlights
            .Where(range => range.Start >= 0 && range.End <= label.Length && range.Start < range.End)
            .OrderBy(range => range.Start)
            .ToList();
        var at = 0;

        foreach (var range in ranges)
        {
            var start = Math.Max(range.Start, at);

            if (start >= range.End)
                continue;
            if (start > at)
                AddSpan(label[at..start], foreground, FontStyle.Plain);
            AddSpan(label[start..range.End], matchColor, FontStyle.Bold);
            at = range.End;
        }

        if (at < label.Length)
            AddSpan(label[at..], foreground, FontStyle.Plain);
        else if (label.Length == 0)
            AddSpan(" ", foreground, FontStyle.Plain);
    }
}
