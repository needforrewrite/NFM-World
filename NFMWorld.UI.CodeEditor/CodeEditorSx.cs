using NFMWorld.Reactor.Sx;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Sx factory for <see cref="CodeEditor"/>.</summary>
public static class CodeEditorSx
{
    /// <summary>
    /// Builds a code editor. <paramref name="text"/> is the external value: changing a signal
    /// it reads reloads the editor and resets caret and scroll; typing reports through
    /// <paramref name="onchange"/>.
    /// </summary>
    public static CodeEditor CodeEditor(
        Func<Styles>? style = null,
        Func<string?>? text = null,
        Action<string>? onchange = null,
        string? language = null,
        Func<EditorTheme>? theme = null,
        Func<EditorOptions>? options = null
    )
    {
        var node = new NFMWorld.Reactor.CodeEditing.CodeEditor();
        var defaults = node.Styles;
        if (language is not null)
            node.Model.SetLanguage(language);
        if (style is not null)
            node.Bind(b => b.Bind(style, value => node.Styles = defaults.Over(value)));
        if (theme is not null)
            node.Bind(b => b.Bind(theme, value => node.SetTheme(value ?? EditorTheme.VsDark())));
        if (options is not null)
            node.Bind(b => b.Bind(options, value => node.UpdateOptions(value ?? new EditorOptions())));
        if (text is not null)
            node.Bind(b => b.Bind(text, value => node.SetTextExternal(value ?? "")));
        node.TextChanged = onchange;

        return node;
    }
}
