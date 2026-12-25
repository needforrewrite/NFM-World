namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Shared constants of the cursor core.</summary>
public static class Cursor
{
    /// <summary>Monaco's <c>USUAL_WORD_SEPARATORS</c>.</summary>
    public const string UsualWordSeparators = "`~!@#$%^&*()-=+[{]}\\|;:'\",.<>/?";
}

/// <summary>How pasting text into multiple cursors distributes it (Monaco <c>editor.multiCursorPaste</c>).</summary>
public enum MultiCursorPaste
{
    /// <summary>Each cursor gets one line of the pasted text when the line count matches the cursor count.</summary>
    Spread,
    /// <summary>Each cursor gets the full text.</summary>
    Full,
}

/// <summary>When typing an opening character auto-inserts its closing pair.</summary>
public enum AutoClosingStrategy
{
    /// <summary>Always auto-close.</summary>
    Always,
    /// <summary>Auto-close when the next character is in the language's <c>autoCloseBefore</c> set (or the default set).</summary>
    LanguageDefined,
    /// <summary>Auto-close only before whitespace.</summary>
    BeforeWhitespace,
    /// <summary>Never auto-close.</summary>
    Never,
}

/// <summary>When typing over or deleting an auto-inserted closing character applies.</summary>
public enum AutoClosingEditStrategy
{
    /// <summary>For any matching closing character.</summary>
    Always,
    /// <summary>Only for closing characters the editor inserted itself.</summary>
    Auto,
    /// <summary>Never.</summary>
    Never,
}

/// <summary>Which typed characters wrap a selection.</summary>
public enum AutoSurroundStrategy
{
    /// <summary>Quotes and brackets from the language's surrounding pairs.</summary>
    LanguageDefined,
    /// <summary>Only quotes.</summary>
    Quotes,
    /// <summary>Only brackets.</summary>
    Brackets,
    /// <summary>Never.</summary>
    Never,
}

/// <summary>How much the editor adjusts indentation when typing and pressing Enter. Ordered: each level includes the ones before it.</summary>
public enum AutoIndent
{
    /// <summary>No automatic indentation; Enter inserts a bare line break.</summary>
    None,
    /// <summary>Keep the current line's indentation.</summary>
    Keep,
    /// <summary>Also honor the language's brackets (<c>{|}</c> + Enter indents).</summary>
    Brackets,
    /// <summary>Also apply the language's onEnter rules.</summary>
    Advanced,
    /// <summary>Also apply the language's indentation rules.</summary>
    Full,
}

/// <summary>The subset of Monaco's <c>CursorConfiguration</c> that the cursor core uses.</summary>
public sealed class CursorConfig
{
    /// <summary>Width of a tab character in visible columns.</summary>
    public int TabSize { get; set; } = 4;

    /// <summary>Visible columns per indentation level.</summary>
    public int IndentSize { get; set; } = 4;

    /// <summary>Whether indenting inserts spaces rather than tabs.</summary>
    public bool InsertSpaces { get; set; } = true;

    /// <summary>Characters that separate words.</summary>
    public string WordSeparators { get; set; } = Cursor.UsualWordSeparators;

    /// <summary>Left/Right move over a tab stop's worth of leading spaces at once.</summary>
    public bool StickyTabStops { get; set; }

    public MultiCursorPaste MultiCursorPaste { get; set; } = MultiCursorPaste.Spread;

    /// <summary>Copy and cut with an empty selection act on the whole line.</summary>
    public bool EmptySelectionClipboard { get; set; } = true;

    /// <summary>Backspace inside indentation deletes to the previous indent stop, and Tab/Shift+Tab snap to indent stops.</summary>
    public bool UseTabStops { get; set; } = true;

    /// <summary>Deleting a line break also deletes the next line's leading whitespace.</summary>
    public bool TrimWhitespaceOnDelete { get; set; }

    public AutoClosingStrategy AutoClosingBrackets { get; set; } = AutoClosingStrategy.LanguageDefined;

    public AutoClosingStrategy AutoClosingQuotes { get; set; } = AutoClosingStrategy.LanguageDefined;

    public AutoClosingStrategy AutoClosingComments { get; set; } = AutoClosingStrategy.LanguageDefined;

    public AutoClosingEditStrategy AutoClosingOvertype { get; set; } = AutoClosingEditStrategy.Auto;

    public AutoClosingEditStrategy AutoClosingDelete { get; set; } = AutoClosingEditStrategy.Auto;

    public AutoSurroundStrategy AutoSurround { get; set; } = AutoSurroundStrategy.LanguageDefined;

    public AutoIndent AutoIndent { get; set; } = NFMWorld.Reactor.CodeEditing.AutoIndent.Full;

    public int VisibleColumnFromColumn(ICursorModel model, TextPosition p) =>
        Strings.VisibleColumnFromColumn(model.LineContent(p.Row), p.Column, TabSize);

    /// <summary>Monaco <c>CursorConfiguration.columnFromVisibleColumn</c>.</summary>
    public int ColumnFromVisibleColumn(ICursorModel model, int row, long visibleColumn) =>
        Math.Min(
            Strings.ColumnFromVisibleColumn(model.LineContent(row), visibleColumn, TabSize),
            model.LineMaxColumn(row)
        );

    public string NormalizeIndentation(string s) =>
        Strings.NormalizeIndentation(s, IndentSize, InsertSpaces);
}
