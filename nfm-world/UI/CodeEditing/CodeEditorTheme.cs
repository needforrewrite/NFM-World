namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The dark theme used by the stage and <c>.rad</c> editors.</summary>
public static class CodeEditorTheme
{
    public const string Name = "nfmw";

    public static EditorTheme Nfmw { get; } = Create();

    public static EditorTheme Create()
    {
        var colors = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["editor.background"] = "#060C18",
            ["editorGutter.background"] = "#060C18",
            ["minimap.background"] = "#060C18",
            ["editorStickyScroll.background"] = "#060C18",
            ["editor.foreground"] = "#DCE8FF",
            ["editorLineNumber.foreground"] = "#4A5E86",
            ["editorLineNumber.activeForeground"] = "#C8D8FF",
            ["editor.selectionBackground"] = "#24477F",
            ["editor.inactiveSelectionBackground"] = "#1B2C4B",
            ["editor.lineHighlightBorder"] = "#14213A",
            ["editorWidget.background"] = "#0E1830",
            ["editorWidget.border"] = "#3A5488",
            ["editorCursor.foreground"] = "#FFFFFF",
        };

        TokenRule Rule(string token, string color) => new(
            RuleKind.Monaco,
            token,
            new TokenStyle { Foreground = EditorColors.ParseHexColor(color) }
        );

        TokenRule[] rules =
        [
            Rule("keyword", "#80AAFF"),
            Rule("number", "#B5E3A8"),
            Rule("string", "#FFC98A"),
            Rule("type", "#5FD8C8"),
            Rule("comment", "#6F83A6"),
            Rule("tag", "#D79BFF"),
            Rule("annotation", "#FF9EA8"),
        ];

        return EditorTheme.Define(Name, EditorTheme.VsDark(), inherit: true, rules, colors);
    }
}
