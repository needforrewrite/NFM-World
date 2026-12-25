using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>How line numbers are shown in the gutter.</summary>
public enum LineNumbers
{
    /// <summary>Absolute line numbers (the default).</summary>
    On,
    /// <summary>No line numbers; the gutter has no number column.</summary>
    Off,
    /// <summary>Distance from the primary cursor's line; that line shows its absolute number.</summary>
    Relative,
    /// <summary>Every 10th line, plus the current line.</summary>
    Interval,
}

/// <summary>Which part of the current line is highlighted.</summary>
public enum RenderLineHighlight
{
    None,
    Gutter,
    Line,
    All,
}

/// <summary>How the editor soft-wraps lines.</summary>
public enum WordWrap
{
    Off,
    On,
    WordWrapColumn,
    Bounded,
}

/// <summary>When the fold chevrons are shown.</summary>
public enum ShowFoldingControls
{
    Always,
    Mouseover,
    Never,
}

/// <summary>Cursor shapes.</summary>
public enum CursorStyle
{
    /// <summary>A vertical bar <see cref="EditorOptions.CursorWidth"/> pixels wide.</summary>
    Line,
    /// <summary>A box covering the character after the cursor.</summary>
    Block,
    /// <summary>A 2px bar under the character after the cursor.</summary>
    Underline,
    /// <summary>A 1px vertical bar.</summary>
    LineThin,
}

/// <summary>Minimap options.</summary>
public sealed class MinimapOptions
{
    public MinimapOptions Clone() => (MinimapOptions)MemberwiseClone();

    /// <summary>Whether the minimap is shown.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Columns rendered.</summary>
    public int MaxColumn { get; set; } = 120;

    /// <summary>1 or 2: pixels per character column and half the line height.</summary>
    public float Scale { get; set; } = 1f;

    /// <summary><c>true</c> always shows the slider, <c>false</c> on mouse over.</summary>
    public bool AlwaysShowSlider { get; set; }
}

/// <summary>Sticky scroll options.</summary>
public sealed class StickyScrollOptions
{
    public StickyScrollOptions Clone() => (StickyScrollOptions)MemberwiseClone();

    /// <summary>Whether sticky scroll is on.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Most header lines pinned at once.</summary>
    public int MaxLineCount { get; set; } = 5;
}

/// <summary>Options for one code editor view.</summary>
public sealed class EditorOptions
{
    public EditorOptions Clone()
    {
        var copy = (EditorOptions)MemberwiseClone();
        copy.Minimap = Minimap.Clone();
        copy.StickyScroll = StickyScroll.Clone();

        return copy;
    }

    /// <summary>Font family.</summary>
    public FontFamily FontFamily { get; set; } = FontFamily.RobotoMono;

    /// <summary>Font size in unscaled pixels.</summary>
    public float FontSize { get; set; } = 13f;

    /// <summary><c>null</c> computes it from the font size (font size x 1.35, rounded).</summary>
    public float? LineHeight { get; set; }
    public LineNumbers LineNumbers { get; set; } = LineNumbers.On;

    /// <summary>The number column is at least this many digits wide.</summary>
    public int LineNumbersMinChars { get; set; } = 3;

    /// <summary>Space between line numbers and text, in unscaled pixels.</summary>
    public float LineDecorationsWidth { get; set; } = 10f;
    public bool GlyphMargin { get; set; } = true;
    public RenderLineHighlight RenderLineHighlight { get; set; } = RenderLineHighlight.Line;
    public CursorStyle CursorStyle { get; set; } = CursorStyle.Line;

    /// <summary>Width of the <see cref="CursorStyle.Line"/> cursor, in unscaled pixels.</summary>
    public float CursorWidth { get; set; } = 2f;
    public bool CursorBlinking { get; set; } = true;
    public bool ScrollBeyondLastLine { get; set; } = true;
    public bool ReadOnly { get; set; }

    /// <summary>Characters that end a word for word navigation, double-click selection and whole-word search.</summary>
    public string WordSeparators { get; set; } = "`~!@#$%^&*()-=+[{]}\\|;:'\",.<>/?";

    /// <summary>Vertical scrollbar width, in unscaled pixels; 0 hides it.</summary>
    public float VerticalScrollbarSize { get; set; } = 10f;

    /// <summary>Horizontal scrollbar height, in unscaled pixels; 0 hides it.</summary>
    public float HorizontalScrollbarSize { get; set; } = 10f;

    /// <summary>Scales the wheel line step (one line height).</summary>
    public float MouseWheelScrollSensitivity { get; set; } = 1f;
    public bool EmptySelectionClipboard { get; set; } = true;
    public bool StickyTabStops { get; set; }
    public WordWrap WordWrap { get; set; } = WordWrap.Off;

    /// <summary>Wrap column in characters.</summary>
    public int WordWrapColumn { get; set; } = 80;
    public WrappingIndent WrappingIndent { get; set; } = WrappingIndent.Same;
    public bool Folding { get; set; } = true;
    public ShowFoldingControls ShowFoldingControls { get; set; } = ShowFoldingControls.Mouseover;
    public AutoClosingStrategy AutoClosingBrackets { get; set; } = AutoClosingStrategy.LanguageDefined;
    public AutoClosingStrategy AutoClosingQuotes { get; set; } = AutoClosingStrategy.LanguageDefined;
    public AutoClosingStrategy AutoClosingComments { get; set; } = AutoClosingStrategy.LanguageDefined;
    public AutoClosingEditStrategy AutoClosingOvertype { get; set; } = AutoClosingEditStrategy.Auto;
    public AutoClosingEditStrategy AutoClosingDelete { get; set; } = AutoClosingEditStrategy.Auto;
    public AutoSurroundStrategy AutoSurround { get; set; } = AutoSurroundStrategy.LanguageDefined;
    public AutoIndent AutoIndent { get; set; } = AutoIndent.Full;
    public bool MatchBrackets { get; set; } = true;
    public bool QuickSuggestions { get; set; } = true;
    public MinimapOptions Minimap { get; set; } = new();
    public StickyScrollOptions StickyScroll { get; set; } = new();

    /// <summary>
    /// The line height in pixels: <see cref="LineHeight"/>, or the font size times 1.35, rounded.
    /// </summary>
    public float ResolvedLineHeight() =>
        LineHeight ?? MathF.Round(FontSize * 1.35f, MidpointRounding.AwayFromZero);
}
