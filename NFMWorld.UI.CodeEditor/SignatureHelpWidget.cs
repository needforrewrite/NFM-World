using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;
using SxApi = NFMWorld.Reactor.Sx.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The parameter hints card shown while typing a call.</summary>
public sealed class SignatureHelpWidget : View
{
    private readonly MarkdownStyle _style;
    private readonly EditorTheme _theme;

    public SignatureHelpWidget(SignatureHelp help, MarkdownStyle style, EditorTheme theme)
    {
        _style = style;
        _theme = theme;
        IsFocusable = false;
        Styles = SxApi.Styles(
            maxWidth: 500f,
            flexDirection: FlexDirection.Column,
            gapRow: 4f,
            paddingTop: 6f,
            paddingBottom: 6f,
            paddingLeft: 6f,
            paddingRight: 6f,
            backgroundColor: theme.Colors.WidgetBackground,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: theme.Colors.WidgetBorder
        );
        MousePressed = @event => @event.StopPropagation();
        SetHelp(help);
    }

    public void SetHelp(SignatureHelp help)
    {
        var colors = _theme.Colors;
        while (Children.Count > 0)
            RemoveAt(0);

        if (help.ActiveSignature < 0 || help.ActiveSignature >= help.Signatures.Count)
            return;
        var signature = help.Signatures[help.ActiveSignature];
        var active = signature.ActiveParameter ?? help.ActiveParameter;

        var head = new View();
        head.Styles = SxApi.Styles(
            flexDirection: FlexDirection.Row,
            gapColumn: 6f,
            alignItems: Align.Center
        );

        if (help.Signatures.Count > 1)
        {
            head.AddChild(new Text
            {
                TextContent = $"{help.ActiveSignature + 1}/{help.Signatures.Count}",
                TextStyles = new TextStyles
                {
                    ForegroundColor = colors.WidgetForeground,
                    FontSize = _style.FontSize,
                },
            });
        }

        head.AddChild(Label(signature.Label, active, signature.Parameters, colors));
        AddChild(head);

        if (active >= 0
            && active < signature.Parameters.Count
            && signature.Parameters[active].Documentation is { } parameterDoc)
        {
            AddChild(new MarkdownView(parameterDoc.Text, _style));
        }

        if (signature.Documentation is { } documentation)
            AddChild(new MarkdownView(documentation.Text, _style));
    }

    private View Label(
        string label,
        int active,
        IReadOnlyList<ParameterInformation> parameters,
        EditorColors colors
    )
    {
        var row = new View();
        row.Styles = SxApi.Styles(flexDirection: FlexDirection.Row, alignItems: Align.Center);

        void AddSpan(string text, Color color, FontStyle style)
        {
            if (text.Length == 0)
                return;
            row.AddChild(new Text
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

        OffsetRange? range = null;
        if (active >= 0 && active < parameters.Count)
            range = ParameterRange(label, parameters[active]);

        if (range is not { } highlight || highlight.Start < 0 || highlight.End > label.Length || highlight.Start >= highlight.End)
        {
            AddSpan(label, colors.WidgetForeground, FontStyle.Plain);

            return row;
        }

        AddSpan(label[..highlight.Start], colors.WidgetForeground, FontStyle.Plain);
        AddSpan(label[highlight.Start..highlight.End], colors.InputOptionActiveBorder, FontStyle.Bold);
        AddSpan(label[highlight.End..], colors.WidgetForeground, FontStyle.Plain);

        return row;
    }

    private static OffsetRange? ParameterRange(string label, ParameterInformation parameter)
    {
        if (parameter.Text is { } parameterText)
        {
            var index = label.IndexOf(parameterText, StringComparison.Ordinal);

            if (index < 0)
                return null;

            return new OffsetRange(index, index + parameterText.Length);
        }

        if (parameter.Range is not { } units)
            return null;
        var startOffset = -1;
        var endOffset = -1;
        var unit = 0;

        for (var i = 0; i < label.Length; i++)
        {
            if (unit == units.Start)
                startOffset = i;
            if (unit == units.End)
                endOffset = i;
            unit += char.IsHighSurrogate(label[i]) && i + 1 < label.Length && char.IsLowSurrogate(label[i + 1]) ? 2 : 1;
        }

        if (unit == units.End)
            endOffset = label.Length;

        if (startOffset < 0 || endOffset < 0)
            return null;

        return new OffsetRange(startOffset, endOffset);
    }
}
