using System.Numerics;
using System.Text;
using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor.Sx;
using SxApi = NFMWorld.Reactor.Sx.Sx;
using static NFMWorld.DriverInterface.DriverInterface.TheGraphics;

namespace NFMWorld.Reactor.CodeEditing;

// Layout constants, in unscaled units.
internal static class EditorMetrics
{
    public const float GlyphMarginWidth = 18f;
    public const float MinSlider = 20f;
    public const float FoldControlMax = 18f;
}

internal readonly record struct EditorRect(float X, float Y, float Width, float Height)
{
    public float Left => X;
    public float Top => Y;
    public float Right => X + Width;
    public float Bottom => Y + Height;

    public bool Contains(Vector2 p) => p.X >= X && p.X < X + Width && p.Y >= Y && p.Y < Y + Height;
    public bool Contains(float x, float y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
    public Vector2 Center => new(X + Width / 2f, Y + Height / 2f);
}

internal sealed class TextMetrics
{
    public required Font Font { get; init; }
    public required float Scale { get; init; }
    public required float FontSize { get; init; }
    public required float LineHeight { get; init; }
    public required float EmWidth { get; init; }
    public required IFontMetrics FontMetrics { get; init; }
    public float FontLineHeight => FontMetrics.LineHeight;

    public float MeasureTextWidth(string text) => FontMetrics.MeasureText(text).X;

    public Font StyledFont(TokenStyle style)
    {
        var flags = FontStyle.Plain;
        if (style.Bold)
            flags |= FontStyle.Bold;
        if (style.Italic)
            flags |= FontStyle.Italic;

        return flags == FontStyle.Plain ? Font : new Font(Font.FontFamily, flags, Font.Size);
    }
}

internal readonly record struct RowSegment(
    int ViewLine,
    int Row,
    int ColumnStart,
    int ColumnEnd,
    int StartVisibleColumn,
    int Indent,
    bool IsLastSegment);

internal readonly record struct TextRun(int Start, int End, TokenStyle Style);

internal readonly record struct InjectedGeom(int Start, int End, TokenStyle Style, Color? Background);

internal sealed class LineLayout
{
    public int ViewLine { get; init; }
    public int Row { get; init; }
    public int ColumnStart { get; init; }
    public int ColumnEnd { get; init; }
    public bool IsLastSegment { get; init; }
    public int Indent { get; init; }
    public float IndentX { get; init; }
    public string DisplayText { get; init; } = "";
    public int[] ColumnDisplayIndex { get; init; } = [];
    public bool Ascii { get; init; }
    public float EmWidth { get; init; }
    public IFontMetrics FontMetrics { get; init; } = null!;
    public List<TextRun> Runs { get; init; } = [];
    public List<InjectedGeom> Injected { get; init; } = [];
    private float[]? _prefixWidths;
    private float _displayWidth;

    public int DisplayLength => DisplayText.Length;

    public float XForDisplayIndex(int index)
    {
        index = Math.Clamp(index, 0, DisplayLength);

        if (Ascii)
            return index * EmWidth;
        EnsurePrefixWidths();

        return _prefixWidths![index];
    }

    private void EnsurePrefixWidths()
    {
        if (_prefixWidths is not null)
            return;
        var widths = new float[DisplayLength + 1];
        var current = 0f;
        var i = 0;

        while (i < DisplayLength)
        {
            widths[i] = current;
            int units = 1;
            if (char.IsHighSurrogate(DisplayText[i])
                && i + 1 < DisplayLength
                && char.IsLowSurrogate(DisplayText[i + 1]))
                units = 2;
            current += FontMetrics.MeasureText(DisplayText.AsSpan(i, units)).X;
            for (var u = 1; u <= units; u++)
                widths[i + u] = current;
            i += units;
        }

        _prefixWidths = widths;
        _displayWidth = current;
    }

    public float Width()
    {
        if (Ascii)
            return IndentX + DisplayLength * EmWidth;
        EnsurePrefixWidths();

        return IndentX + _displayWidth;
    }

    public float XForColumn(int column)
    {
        column = Math.Clamp(column, ColumnStart, ColumnEnd);
        var index = ColumnDisplayIndex.Length > 0
            ? ColumnDisplayIndex[Math.Clamp(column - ColumnStart, 0, ColumnDisplayIndex.Length - 1)]
            : 0;

        return IndentX + XForDisplayIndex(index);
    }

    public int ColumnForX(float x)
    {
        if (ColumnDisplayIndex.Length == 0)
            return ColumnStart;
        var local = x - IndentX;
        int displayIndex;

        if (Ascii)
        {
            displayIndex = (int)MathF.Round(local / Math.Max(EmWidth, 0.001f));
        }
        else
        {
            EnsurePrefixWidths();
            var widths = _prefixWidths!;
            int lo = 0, hi = DisplayLength;

            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (widths[mid] < local)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            displayIndex = lo;
            if (lo > 0 && local - widths[lo - 1] < Math.Abs(widths[lo] - local))
                displayIndex = lo - 1;
        }

        displayIndex = Math.Clamp(displayIndex, 0, DisplayLength);
        int low = 0, high = ColumnDisplayIndex.Length;

        while (low < high)
        {
            var mid = (low + high) / 2;
            if (ColumnDisplayIndex[mid] < displayIndex)
                low = mid + 1;
            else
                high = mid;
        }

        var index = Math.Min(low, ColumnDisplayIndex.Length - 1);
        if (index > 0 && ColumnDisplayIndex[index] == ColumnDisplayIndex[index - 1])
            index--;

        return Math.Clamp(ColumnStart + index, ColumnStart, ColumnEnd);
    }

    public bool Contains(TextPosition point) =>
        point.Row == Row
        && ColumnStart <= point.Column
        && (point.Column < ColumnEnd || (point.Column == ColumnEnd && IsLastSegment));
}

internal readonly record struct FoldControl(int Row, EditorRect Bounds, bool Collapsed);

internal readonly record struct ScrollbarLayout(EditorRect Track, EditorRect Thumb, float Ratio);

internal sealed class MinimapLayout
{
    public required EditorRect Bounds { get; init; }
    public required EditorRect Slider { get; init; }
    public required float DragRatio { get; init; }
    public required float LineHeight { get; init; }
    public required float Scroll { get; init; }
}

internal readonly record struct MinimapBlock(float X, float Y, float Width, float Height, Color Color);

internal readonly record struct MinimapKey(int Version, int First, int Last, EditorTheme Theme, int WrapColumn, int Tokenized);

internal sealed class MinimapCache
{
    public MinimapKey? Key { get; set; }
    public int First { get; set; }
    public List<MinimapBlock> Blocks { get; set; } = [];
}

internal readonly record struct StickyLine(int Row, float Top, LineLayout Line, string? NumberText, float NumberWidth);

internal readonly record struct DecorationQuad(EditorRect Bounds, Color? Background, Color? Border);

internal readonly record struct DecorationUnderlineGeom(float X, float Y, float Width, Color Color, bool Wavy);

internal readonly record struct GutterBar(EditorRect Bounds, Color Color);

internal readonly record struct GlyphGeom(float X, float Y, string Text, Color Color);

internal readonly record struct GutterNumber(float Top, float X, string Text, Color Color);

internal readonly record struct RulerMark(EditorRect Bounds, Color Color);

internal sealed class ZoneLayout
{
    private readonly List<(long After, float Height)> _zones;

    public ZoneLayout(IEnumerable<(long After, float Height)> zones)
    {
        _zones = zones.OrderBy(zone => zone.After).ToList();
    }

    public float Total()
    {
        var total = 0f;
        foreach (var (_, height) in _zones)
            total += height;

        return total;
    }

    /// <summary>Total height of zones above view line <paramref name="line"/>.</summary>
    public float Above(int line)
    {
        var total = 0f;

        foreach (var (after, height) in _zones)
        {
            if (after >= line)
                break;
            total += height;
        }

        return total;
    }

    /// <summary>Content y of the top of view line <paramref name="line"/>.</summary>
    public float LineY(int line, float lineHeight) => lineHeight * line + Above(line);

    /// <summary>The last view line starting at or above content y <paramref name="y"/>.</summary>
    public int LineAt(float y, float lineHeight, int lineCount)
    {
        if (lineCount <= 0)
            return 0;
        int lo = 0, hi = lineCount - 1;

        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (LineY(mid, lineHeight) <= y)
                lo = mid;
            else
                hi = mid - 1;
        }

        return lo;
    }
}

internal sealed class EditorLayout
{
    public required EditorRect Bounds { get; init; }
    public required float GutterWidth { get; init; }
    public required EditorRect TextBounds { get; init; }
    public required TextMetrics Metrics { get; init; }
    public required float ScrollTop { get; init; }
    public required float ScrollLeft { get; init; }
    public required float MaxScrollTop { get; init; }
    public required float MaxScrollLeft { get; init; }
    public required List<LineLayout> Lines { get; init; }
    public required List<FoldControl> FoldControls { get; init; }
    public required List<(float X, float Top)> FoldPlaceholders { get; init; }
    public required bool ShowFoldControls { get; init; }
    public required ZoneLayout Zones { get; init; }
    public required List<EditorRect> WidgetBounds { get; init; }
    public required MinimapLayout? Minimap { get; init; }
    public required List<MinimapBlock> MinimapBlocks { get; init; }
    public required bool MinimapSliderVisible { get; init; }
    public required List<(int Row, EditorRect Bounds)> StickyBounds { get; init; }
    public required List<StickyLine> StickyLines { get; init; }
    public required ScrollbarLayout? VerticalScrollbar { get; init; }
    public required ScrollbarLayout? HorizontalScrollbar { get; init; }
    public required List<DecorationQuad> DecorationQuads { get; init; }
    public required List<DecorationUnderlineGeom> DecorationUnderlines { get; init; }
    public required List<GutterBar> GutterBars { get; init; }
    public required List<GlyphGeom> Glyphs { get; init; }
    public required List<GutterNumber> GutterNumbers { get; init; }
    public required List<RulerMark> RulerMarks { get; init; }
    public required List<EditorRect> CursorQuads { get; init; }
    public required List<int> CursorViewLines { get; init; }
    public required List<Selection> Selections { get; init; }
    public required float NumbersRight { get; init; }
    public required float GlyphWidth { get; init; }
    public required float NumbersWidth { get; init; }
    public required float FoldingWidth { get; init; }
    public required float LineDecorationsWidth { get; init; }

    public int PageRows() =>
        Math.Max(1, (int)MathF.Floor(TextBounds.Height / Math.Max(Metrics.LineHeight, 0.001f)));

    public LineLayout? LineForPoint(TextPosition point)
    {
        foreach (var line in Lines)
        {
            if (line.Contains(point))
                return line;
        }

        return null;
    }

    public LineLayout? ViewLine(int viewLine)
    {
        if (Lines.Count == 0)
            return null;
        var index = viewLine - Lines[0].ViewLine;

        return index >= 0 && index < Lines.Count ? Lines[index] : null;
    }

    public float TextOriginX => TextBounds.X - ScrollLeft;

    public float LineTop(int viewLine) =>
        Bounds.Y + Zones.LineY(viewLine, Metrics.LineHeight) - ScrollTop;
}

public sealed partial class CodeEditor
{
    private WrapSettings? _lastWrap;
    private MinimapCache _minimapCache = new();

    /// <summary>Lays out the visible rows and embedded views from the current state.</summary>
    private bool BuildLayout()
    {
        var scale = Math.Max(G.Scale, 0.01f);
        var bounds = new EditorRect(LayoutPaddingPosition.X, LayoutPaddingPosition.Y, LayoutPaddingSize.X, LayoutPaddingSize.Y);
        var options = _options;
        var theme = _theme;
        var colors = theme.Colors;
        var font = new Font(options.FontFamily, FontStyle.Plain, options.FontSize * G.Scale);
        var fontMetrics = G.GetFontMetrics(font);
        var emWidth = fontMetrics.MeasureText(new string('0', 64)).X / 64f;
        if (float.IsNaN(emWidth) || emWidth <= 0f)
            emWidth = 0.6f * options.FontSize * G.Scale;
        var lineHeight = options.ResolvedLineHeight() * G.Scale;
        var metrics = new TextMetrics
        {
            Font = font,
            Scale = scale,
            FontSize = options.FontSize * G.Scale,
            LineHeight = lineHeight,
            EmWidth = emWidth,
            FontMetrics = fontMetrics,
        };
        var tabSize = Math.Max(1, _model.Options.TabSize);
        var lineCount = _snapshot.Rope.LineCount;

        // Gutter: [glyph margin][line numbers][line decorations + folding].
        var digits = lineCount.ToString().Length;
        var numberChars = Math.Max(digits, options.LineNumbersMinChars);
        var numbersWidth = options.LineNumbers == LineNumbers.Off ? 0f : metrics.EmWidth * numberChars;
        var glyphWidth = options.GlyphMargin ? EditorMetrics.GlyphMarginWidth * scale : 0f;
        var lineDecorationsWidth = options.LineDecorationsWidth * scale;
        var foldingWidth = options.Folding ? Math.Min(lineHeight, EditorMetrics.FoldControlMax * scale) : 0f;
        var gutterWidth = MathF.Round(glyphWidth + numbersWidth + lineDecorationsWidth + foldingWidth);

        var vbar = options.VerticalScrollbarSize * scale;
        var hbar = options.HorizontalScrollbarSize * scale;
        var viewportHeight = bounds.Height;
        var minimapWidth = options.Minimap.Enabled
            ? Math.Min(options.Minimap.MaxColumn * options.Minimap.Scale * scale, bounds.Width / 4f)
            : 0f;
        var textWidth = Math.Max(0f, bounds.Width - gutterWidth - vbar - minimapWidth);

        var wrapColumn = options.WordWrap switch
        {
            WordWrap.Off => (int?)null,
            WordWrap.On => Math.Max(1, (int)MathF.Floor((textWidth - metrics.EmWidth) / Math.Max(metrics.EmWidth, 0.001f))),
            WordWrap.WordWrapColumn => Math.Max(1, options.WordWrapColumn),
            WordWrap.Bounded => Math.Min(
                Math.Max(1, (int)MathF.Floor((textWidth - metrics.EmWidth) / Math.Max(metrics.EmWidth, 0.001f))),
                Math.Max(1, options.WordWrapColumn)
            ),
            _ => null,
        };
        WrapSettings? wrap = wrapColumn is { } column
            ? new WrapSettings { Column = column, TabSize = tabSize, Indent = options.WrappingIndent, KeepAll = false }
            : null;
        _lastWrap = wrap;
        SyncViewLines(wrap);

        var viewLines = _viewLines;
        var viewLineCount = Math.Max(1, viewLines.LineCount);
        var snapshot = _snapshot;

        // View zones: after the last view line of their row; hidden in folds.
        var zoneSpecs = new List<(long After, float Height, ZoneState Zone)>();
        var buffer = _model.Buffer;

        foreach (var zone in _widgets.Zones)
        {
            long after;

            if (zone.Anchor is { } anchor)
            {
                var row = buffer.Rope.OffsetToPosition(buffer.Resolve(anchor)).Row;

                if (viewLines.IsRowHidden(row))
                    continue;
                var first = viewLines.FirstViewLineOfRow(row);
                var next = viewLines.FirstViewLineOfRow(row + 1);
                after = Math.Max(first + 1, next) - 1;
            }
            else
            {
                after = -1;
            }

            zoneSpecs.Add((after, zone.Height.Resolve(lineHeight), zone));
        }

        var zones = new ZoneLayout(zoneSpecs.Select(spec => (spec.After, spec.Height)));
        var contentHeight = lineHeight * viewLineCount
                            + zones.Total()
                            + (options.ScrollBeyondLastLine ? Math.Max(viewportHeight - lineHeight, 0f) : 0f);
        var maxScrollTop = Math.Max(contentHeight - viewportHeight, 0f);

        var contentWidth = wrap is not null
            ? textWidth
            : metrics.EmWidth * (snapshot.Rope.LongestRowLength + 2);
        var showHbar = contentWidth > textWidth;
        var textHeight = showHbar ? Math.Max(viewportHeight - hbar, 0f) : viewportHeight;

        var selections = _cursors.Selections;
        var primary = selections.Count > 0 ? selections[0].Head : TextPosition.Zero;
        var primaryViewLine = viewLines.ToView(primary, false).Line;

        if (_autoscrollRequested)
        {
            var top = zones.LineY(primaryViewLine, lineHeight);
            var bottom = top + lineHeight;
            if (top < _scrollTop)
                _scrollTop = top;
            else if (bottom > _scrollTop + textHeight)
                _scrollTop = bottom - textHeight;
        }

        _scrollTop = Math.Clamp(_scrollTop, 0f, maxScrollTop);
        var scrollTop = _scrollTop;

        var firstLine = zones.LineAt(scrollTop, lineHeight, viewLineCount);
        var lastLine = zones.LineAt(scrollTop + viewportHeight, lineHeight, viewLineCount);
        var segments = new List<RowSegment>(lastLine - firstLine + 1);
        for (var viewLine = firstLine; viewLine <= lastLine; viewLine++)
            segments.Add(RowSegmentFor(viewLines, viewLine));

        var lastRow = segments.Count > 0 ? segments[^1].Row : 0;
        _model.EnsureRows(lastRow);
        var visibleStart = segments.Count > 0
            ? snapshot.Rope.PositionToOffset(new TextPosition(segments[0].Row, 0))
            : 0;
        var visibleEnd = segments.Count > 0
            ? snapshot.Rope.PositionToOffset(new TextPosition(segments[^1].Row, int.MaxValue))
            : 0;
        var decorations = _model.DecorationsInRange(new OffsetRange(visibleStart, visibleEnd), this);
        var decorationPoints = decorations
            .Select(decoration => (
                Start: snapshot.Rope.OffsetToPosition(decoration.Range.Start),
                End: snapshot.Rope.OffsetToPosition(decoration.Range.End),
                Decoration: decoration))
            .ToList();

        var lines = new List<LineLayout>(segments.Count);

        foreach (var segment in segments)
        {
            var line = BuildLineLayout(snapshot, segment, tabSize, metrics, colors.Foreground, decorationPoints, true);
            contentWidth = Math.Max(contentWidth, line.Width() + metrics.EmWidth * 2);
            lines.Add(line);
        }

        var maxScrollLeft = Math.Max(contentWidth - textWidth, 0f);

        if (_autoscrollRequested)
        {
            var primaryX = 0f;

            foreach (var line in lines)
            {
                if (line.Contains(primary))
                {
                    primaryX = line.XForColumn(primary.Column);

                    break;
                }
            }

            var padding = metrics.EmWidth * 2;
            if (primaryX < _scrollLeft)
                _scrollLeft = Math.Max(primaryX - padding, 0f);
            else if (primaryX + padding > _scrollLeft + textWidth)
                _scrollLeft = primaryX + padding - textWidth;
            _autoscrollRequested = false;
        }

        _scrollLeft = Math.Clamp(_scrollLeft, 0f, maxScrollLeft);
        var scrollLeft = _scrollLeft;
        var textBounds = new EditorRect(bounds.X + gutterWidth, bounds.Y, textWidth, textHeight);

        ScrollbarLayout? verticalScrollbar = null;

        if (maxScrollTop > 0)
        {
            var track = new EditorRect(bounds.Right - vbar, bounds.Y, vbar, viewportHeight);
            var thumbHeight = Math.Max(viewportHeight * (viewportHeight / contentHeight), EditorMetrics.MinSlider * scale);
            thumbHeight = Math.Min(thumbHeight, viewportHeight);
            var travel = viewportHeight - thumbHeight;
            var thumbTop = track.Y + travel * (scrollTop / maxScrollTop);
            verticalScrollbar = new ScrollbarLayout(
                track,
                new EditorRect(track.X, thumbTop, vbar, thumbHeight),
                maxScrollTop / Math.Max(travel, 1f)
            );
        }

        ScrollbarLayout? horizontalScrollbar = null;

        if (showHbar)
        {
            var track = new EditorRect(textBounds.X, bounds.Bottom - hbar, textWidth, hbar);
            var thumbWidth = Math.Max(textWidth * (textWidth / contentWidth), EditorMetrics.MinSlider * scale);
            thumbWidth = Math.Min(thumbWidth, textWidth);
            var travel = textWidth - thumbWidth;
            var thumbLeft = track.X + (maxScrollLeft > 0 ? travel * (scrollLeft / maxScrollLeft) : 0f);
            horizontalScrollbar = new ScrollbarLayout(
                track,
                new EditorRect(thumbLeft, track.Y, thumbWidth, hbar),
                maxScrollLeft / Math.Max(travel, 1f)
            );
        }

        // Fold controls and placeholders.
        var foldControls = new List<FoldControl>();
        var foldPlaceholders = new List<(float X, float Top)>();

        if (options.Folding)
        {
            var collapsed = _folds.CollapsedRows(buffer);
            var left = bounds.X + glyphWidth + numbersWidth + lineDecorationsWidth;

            foreach (var line in lines)
            {
                if (line.ColumnStart != 0)
                    continue;
                var top = bounds.Y + zones.LineY(line.ViewLine, lineHeight) - scrollTop;
                var isCollapsed = collapsed.Any(range => range.Start == line.Row);

                if (isCollapsed || _folds.RangeStartingAt(line.Row) is not null)
                {
                    foldControls.Add(
                        new FoldControl(
                            line.Row,
                            new EditorRect(left, top, foldingWidth, lineHeight),
                            isCollapsed
                        )
                    );
                }
            }

            foreach (var line in lines)
            {
                if (!line.IsLastSegment)
                    continue;
                if (!collapsed.Any(range => range.Start == line.Row))
                    continue;
                var top = bounds.Y + zones.LineY(line.ViewLine, lineHeight) - scrollTop;
                var x = textBounds.X - scrollLeft + line.Width() + metrics.EmWidth / 2f;
                foldPlaceholders.Add((x, top));
            }
        }

        var showFoldControls = options.ShowFoldingControls switch
        {
            ShowFoldingControls.Always => true,
            ShowFoldingControls.Mouseover => _gutterHovered,
            _ => false,
        };

        // Decoration geometry.
        var decorationQuads = new List<DecorationQuad>();
        var decorationUnderlines = new List<DecorationUnderlineGeom>();
        var gutterBars = new List<GutterBar>();
        var glyphs = new List<GlyphGeom>();
        var lineNumberColors = new Dictionary<int, Color>();
        var originX = textBounds.X - scrollLeft;

        foreach (var (start, end, decoration) in decorationPoints)
        {
            var decOptions = decoration.Options;

            foreach (var line in lines)
            {
                if (line.Row < start.Row || line.Row > end.Row)
                    continue;
                var top = bounds.Y + zones.LineY(line.ViewLine, lineHeight) - scrollTop;

                if (decOptions.Background is not null || decOptions.Border is not null)
                {
                    (float From, float To)? range = decOptions.IsWholeLine
                        ? (0f - scrollLeft, textWidth + scrollLeft)
                        : DecorationXRange(line, start, end);

                    if (range is { } r)
                    {
                        decorationQuads.Add(
                            new DecorationQuad(
                                new EditorRect(originX + r.From, top, Math.Max(r.To - r.From, 1f), lineHeight),
                                decOptions.Background,
                                decOptions.Border
                            )
                        );
                    }
                }

                if (decOptions.Underline is { } underline && DecorationXRange(line, start, end) is { } u)
                {
                    decorationUnderlines.Add(
                        new DecorationUnderlineGeom(
                            originX + u.From,
                            top + lineHeight - 3f * scale,
                            Math.Max(u.To - u.From, metrics.EmWidth / 2f),
                            underline.Color,
                            underline.Wavy
                        )
                    );
                }

                if (decOptions.GutterBar is { } barColor)
                {
                    var barLeft = bounds.X + glyphWidth + numbersWidth + 2f * scale;
                    gutterBars.Add(new GutterBar(new EditorRect(barLeft, top, 3f * scale, lineHeight), barColor));
                }

                if (line.ColumnStart == 0)
                {
                    if (decOptions.LineNumberColor is { } numberColor)
                        lineNumberColors[line.Row] = numberColor;

                    if (decOptions.Glyph is { } glyph && line.Row == start.Row)
                    {
                        var width = metrics.MeasureTextWidth(glyph.Text);
                        var x = bounds.X + (glyphWidth - width) / 2f;
                        glyphs.Add(new GlyphGeom(x, top, glyph.Text, glyph.Color));
                    }
                }
            }
        }

        // Overview ruler marks.
        var rulerMarks = new List<RulerMark>();
        var rulerTrack = verticalScrollbar?.Track
                         ?? new EditorRect(bounds.Right - vbar, bounds.Y, vbar, viewportHeight);
        var totalView = Math.Max(viewLineCount, 1);

        foreach (var decoration in _model.AllDecorations(this))
        {
            if (decoration.Options.OverviewRuler is not { } ruler)
                continue;
            var row = snapshot.Rope.OffsetToPosition(decoration.Range.Start).Row;
            var viewLine = viewLines.ToView(new TextPosition(row, 0), false).Line;
            var y = rulerTrack.Y + rulerTrack.Height * (viewLine / (float)totalView);
            var third = rulerTrack.Width / 3f;
            var (x, w) = RulerLane(ruler.Lane, rulerTrack, third);
            rulerMarks.Add(new RulerMark(new EditorRect(x, y, w, 3f * scale), ruler.Color));
        }

        // Cursor quads.
        var cursorQuads = new List<EditorRect>();
        var cursorViewLines = new List<int>();

        foreach (var selection in selections)
        {
            var head = selection.Head;
            var viewLine = viewLines.ToView(head, false).Line;
            cursorViewLines.Add(viewLine);
            var line = LayoutLine(lines, viewLine);

            if (line is null || !line.Contains(head))
                continue;
            var x = originX + line.XForColumn(head.Column);
            var y = bounds.Y + zones.LineY(line.ViewLine, lineHeight) - scrollTop;
            var charWidth = head.Column < line.ColumnEnd
                ? Math.Max(line.XForColumn(head.Column + 1) - line.XForColumn(head.Column), metrics.EmWidth / 2f)
                : metrics.EmWidth;
            cursorQuads.Add(options.CursorStyle switch
            {
                CursorStyle.Line => new EditorRect(x, y, options.CursorWidth * scale, lineHeight),
                CursorStyle.LineThin => new EditorRect(x, y, 1f, lineHeight),
                CursorStyle.Block => new EditorRect(x, y, charWidth, lineHeight),
                CursorStyle.Underline => new EditorRect(x, y + lineHeight - 2f * scale, charWidth, 2f * scale),
                _ => new EditorRect(x, y, options.CursorWidth * scale, lineHeight),
            });
        }

        // Gutter numbers.
        var gutterNumbers = new List<GutterNumber>();
        var numbersRight = bounds.X + glyphWidth + numbersWidth;

        if (options.LineNumbers != LineNumbers.Off)
        {
            foreach (var line in lines)
            {
                if (line.ColumnStart != 0)
                    continue;
                var row = line.Row;
                var isActive = selections.Any(selection => selection.Head.Row == row);
                string label;

                switch (options.LineNumbers)
                {
                    case LineNumbers.Relative when !isActive:
                        label = Math.Abs(primary.Row - row).ToString();

                        break;
                    case LineNumbers.Interval when !isActive && (row + 1) % 10 != 0 && row != 0:

                        continue;
                    default:
                        label = (row + 1).ToString();

                        break;
                }

                var color = lineNumberColors.TryGetValue(row, out var numberColor)
                    ? numberColor
                    : isActive ? colors.ActiveLineNumber : colors.LineNumber;
                var width = metrics.MeasureTextWidth(label);
                var top = bounds.Y + zones.LineY(line.ViewLine, lineHeight) - scrollTop;
                gutterNumbers.Add(new GutterNumber(top, numbersRight - width, label, color));
            }
        }

        // Minimap.
        MinimapLayout? minimap = null;
        var minimapBlocks = new List<MinimapBlock>();
        var minimapSliderVisible = options.Minimap.AlwaysShowSlider || _minimapHovered;

        if (minimapWidth > 0)
        {
            var minimapScale = options.Minimap.Scale * scale;
            var mline = 2f * minimapScale;
            var minimapBounds = new EditorRect(bounds.Right - vbar - minimapWidth, bounds.Y, minimapWidth, viewportHeight);
            var total = mline * viewLineCount;
            var minimapScroll = total > viewportHeight && maxScrollTop > 0
                ? (total - viewportHeight) * (scrollTop / maxScrollTop)
                : 0f;
            var first = Math.Max(0, (int)MathF.Floor(minimapScroll / mline));
            var last = Math.Min(
                Math.Max(0, viewLineCount - 1),
                (int)MathF.Ceiling((minimapScroll + viewportHeight) / mline)
            );
            last = Math.Max(first, last);
            var key = new MinimapKey(
                snapshot.Version,
                first,
                last,
                theme,
                wrapColumn ?? 0,
                _model.Tokenization?.TokenizedRowCount ?? 0
            );

            if (_minimapCache.Key != key)
            {
                _minimapCache = new MinimapCache
                {
                    Key = key,
                    First = first,
                    Blocks = MinimapBlocksFor(viewLines, snapshot, theme, first, last, tabSize, options, minimapScale),
                };
            }

            var originY = minimapBounds.Y + mline * _minimapCache.First - minimapScroll;

            foreach (var block in _minimapCache.Blocks)
            {
                minimapBlocks.Add(
                    new MinimapBlock(
                        minimapBounds.X + block.X,
                        originY + block.Y,
                        block.Width,
                        block.Height,
                        block.Color
                    )
                );
            }

            var firstVisible = zones.LineAt(scrollTop, lineHeight, viewLineCount);
            var visibleLines = Math.Max(viewportHeight / lineHeight, 1f);
            var slider = new EditorRect(
                minimapBounds.X,
                minimapBounds.Y + mline * firstVisible - minimapScroll,
                minimapWidth,
                mline * visibleLines
            );
            var travel = Math.Max(MathF.Min(total, viewportHeight) - slider.Height, 1f);
            minimap = new MinimapLayout
            {
                Bounds = minimapBounds,
                Slider = slider,
                DragRatio = maxScrollTop / travel,
                LineHeight = mline,
                Scroll = minimapScroll,
            };
        }

        // Sticky scroll: headers of the fold ranges enclosing the viewport top.
        var stickyBounds = new List<(int Row, EditorRect Bounds)>();
        var stickyLines = new List<StickyLine>();

        if (options.StickyScroll.Enabled && scrollTop > 0)
        {
            var maxCount = options.StickyScroll.MaxLineCount;
            var stickyRows = new List<(int Start, int End)>();

            while (stickyRows.Count < maxCount)
            {
                var probeY = scrollTop + lineHeight * stickyRows.Count;
                var probeViewLine = zones.LineAt(probeY, lineHeight, viewLineCount);
                var probeRow = viewLines.GetViewLine(probeViewLine).Row;
                var next = _folds.RangesEnclosing(probeRow)
                    .FirstOrDefault(range => stickyRows.Count == 0 || stickyRows[^1].Start < range.StartRow);

                if (next == default)
                    break;
                if (stickyRows.Count > 0 && next.StartRow <= stickyRows[^1].Start)
                    break;
                stickyRows.Add((next.StartRow, next.EndRow));
            }

            for (var ix = 0; ix < stickyRows.Count; ix++)
            {
                var (row, endRow) = stickyRows[ix];
                var top = lineHeight * ix;
                var endLine = Math.Max(viewLines.FirstViewLineOfRow(endRow + 1), 1) - 1;
                var endBottom = zones.LineY(endLine, lineHeight) + lineHeight - scrollTop;
                if (ix + 1 == stickyRows.Count)
                    top = Math.Min(top, endBottom - lineHeight);
                var segment = RowSegmentFor(viewLines, viewLines.FirstViewLineOfRow(row));
                var line = BuildLineLayout(
                    snapshot,
                    segment,
                    tabSize,
                    metrics,
                    colors.Foreground,
                    Array.Empty<(TextPosition Start, TextPosition End, Decoration Decoration)>(),
                    false
                );
                string? number = null;
                var numberWidth = 0f;

                if (options.LineNumbers != LineNumbers.Off)
                {
                    number = (row + 1).ToString();
                    numberWidth = metrics.MeasureTextWidth(number);
                }

                stickyLines.Add(new StickyLine(row, top, line, number, numberWidth));
                stickyBounds.Add(
                    (row, new EditorRect(
                        bounds.X,
                        bounds.Y + top,
                        gutterWidth + textWidth,
                        lineHeight
                    ))
                );
            }
        }

        // Embedded views: view zones, content widgets and overlay widgets.
        var layoutChanged = false;
        var widgetBounds = new List<EditorRect>();
        var zoneLayerChanged = UpdateZoneLayer(gutterWidth, textWidth, textHeight, scale);

        zoneSpecs.Sort((a, b) => a.After.CompareTo(b.After));
        var zoneIndex = 0;

        while (zoneIndex < zoneSpecs.Count)
        {
            var after = zoneSpecs[zoneIndex].After;
            var groupEnd = zoneIndex;
            var groupHeight = 0f;

            while (groupEnd < zoneSpecs.Count && zoneSpecs[groupEnd].After == after)
            {
                groupHeight += zoneSpecs[groupEnd].Height;
                groupEnd++;
            }

            var top = bounds.Y + zones.LineY((int)(after + 1), lineHeight) - groupHeight - scrollTop;

            for (var i = zoneIndex; i < groupEnd; i++)
            {
                var spec = zoneSpecs[i];
                var rect = new EditorRect(textBounds.X, top, textWidth, spec.Height);
                widgetBounds.Add(rect);
                var relY = (top - textBounds.Y) / scale;
                layoutChanged |= PlaceWidget(
                    spec.Zone.View,
                    spec.Zone.BaseDisplay,
                    0f,
                    relY,
                    textWidth / scale,
                    spec.Height / scale,
                    true
                );
                top += spec.Height;
            }

            zoneIndex = groupEnd;
        }

        var bufferForWidgets = _model.Buffer;

        foreach (var widget in _widgets.Content)
        {
            var position = bufferForWidgets.Rope.OffsetToPosition(bufferForWidgets.Resolve(widget.Anchor));
            var line = FindLine(lines, position);

            if (line is null)
            {
                layoutChanged |= HideWidget(widget.View);

                continue;
            }

            var anchorX = originX + line.XForColumn(position.Column);
            var anchorY = bounds.Y + zones.LineY(line.ViewLine, lineHeight) - scrollTop;
            var width = widget.View.LayoutWidth;
            var height = widget.View.LayoutHeight;
            var x = Math.Clamp(Math.Min(anchorX, bounds.Right - width), bounds.X, bounds.Right);
            var above = anchorY - height;
            var below = anchorY + lineHeight;
            float? y = null;

            foreach (var preference in widget.Preference)
            {
                var candidate = preference switch
                {
                    ContentWidgetPreference.Above => above,
                    ContentWidgetPreference.Below => below,
                    ContentWidgetPreference.Exact => anchorY,
                    _ => below,
                };

                if (candidate >= bounds.Y && candidate + height <= bounds.Bottom)
                {
                    y = candidate;

                    break;
                }
            }

            if (y is null)
            {
                if (widget.Preference.Count == 0)
                {
                    layoutChanged |= HideWidget(widget.View);

                    continue;
                }

                y = below;
            }

            var relX = (x - bounds.X) / scale;
            var relY = (y.Value - bounds.Y) / scale;
            layoutChanged |= PlaceWidget(widget.View, widget.BaseDisplay, relX, relY, null, null, false);
            widgetBounds.Add(new EditorRect(x, y.Value, width, height));
        }

        foreach (var widget in _widgets.Overlays)
        {
            var width = widget.View.LayoutWidth;
            var height = widget.View.LayoutHeight;
            // Anchored to the editor's frame, not the text area: the minimap and scrollbar would
            // otherwise push a wide widget (the find bar) past the left edge on narrow panels.
            var right = bounds.Right - widget.View.LayoutMarginRight;
            float x, y;

            switch (widget.Position.Kind)
            {
                case OverlayPositionKind.TopRight:
                    x = right - width;
                    y = bounds.Y;

                    break;
                case OverlayPositionKind.BottomRight:
                    x = right - width;
                    y = bounds.Bottom - height;

                    break;
                case OverlayPositionKind.TopCenter:
                    x = bounds.X + (bounds.Width - width) / 2f;
                    y = bounds.Y;

                    break;
                default:
                    x = bounds.X + widget.Position.Offset.X;
                    y = bounds.Y + widget.Position.Offset.Y;

                    break;
            }

            x = Math.Clamp(x, bounds.X, Math.Max(bounds.X, bounds.Right - width));
            y = Math.Clamp(y, bounds.Y, Math.Max(bounds.Y, bounds.Bottom - height));

            layoutChanged |= PlaceWidget(
                widget.View,
                widget.BaseDisplay,
                (x - bounds.X) / scale,
                (y - bounds.Y) / scale,
                null,
                null,
                false
            );
            widgetBounds.Add(new EditorRect(x, y, width, height));
        }

        var layout = new EditorLayout
        {
            Bounds = bounds,
            GutterWidth = gutterWidth,
            TextBounds = textBounds,
            Metrics = metrics,
            ScrollTop = scrollTop,
            ScrollLeft = scrollLeft,
            MaxScrollTop = maxScrollTop,
            MaxScrollLeft = maxScrollLeft,
            Lines = lines,
            FoldControls = foldControls,
            FoldPlaceholders = foldPlaceholders,
            ShowFoldControls = showFoldControls,
            Zones = zones,
            WidgetBounds = widgetBounds,
            Minimap = minimap,
            MinimapBlocks = minimapBlocks,
            MinimapSliderVisible = minimapSliderVisible,
            StickyBounds = stickyBounds,
            StickyLines = stickyLines,
            VerticalScrollbar = verticalScrollbar,
            HorizontalScrollbar = horizontalScrollbar,
            DecorationQuads = decorationQuads,
            DecorationUnderlines = decorationUnderlines,
            GutterBars = gutterBars,
            Glyphs = glyphs,
            GutterNumbers = gutterNumbers,
            RulerMarks = rulerMarks,
            CursorQuads = cursorQuads,
            CursorViewLines = cursorViewLines,
            Selections = selections.ToList(),
            NumbersRight = numbersRight,
            GlyphWidth = glyphWidth,
            NumbersWidth = numbersWidth,
            FoldingWidth = foldingWidth,
            LineDecorationsWidth = lineDecorationsWidth,
        };

        _layout = layout;
        _hookLayoutChanged = false;
        OnLayoutExtension(layout);

        return layoutChanged || zoneLayerChanged || _hookLayoutChanged;
    }

    private bool UpdateZoneLayer(float gutterWidth, float textWidth, float textHeight, float scale)
    {
        var current = _zoneLayer.Styles;
        var left = gutterWidth / scale;
        var width = textWidth / scale;
        var height = textHeight / scale;

        if (current.Left.PointValue is { } l
            && MathF.Abs(l - left) < 0.01f
            && current.Top.PointValue is { } t
            && MathF.Abs(t) < 0.01f
            && current.Width is { } w
            && w.PointValue is { } wv
            && MathF.Abs(wv - width) < 0.01f
            && current.Height is { } h
            && h.PointValue is { } hv
            && MathF.Abs(hv - height) < 0.01f)
            return false;
        _zoneLayer.Styles = current with
        {
            Position = Position.Absolute,
            Left = left,
            Top = 0f,
            Width = width,
            Height = height,
            Overflow = Overflow.Hidden,
        };

        return true;
    }

    private bool PlaceWidget(Component view, Display baseDisplay, float x, float y, float? width, float? height, bool isZone)
    {
        var styles = view.Styles;
        var changed = false;
        var visible = baseDisplay != Display.None;
        var key = view;
        var previousVisible = _widgetPlacement.TryGetValue(key, out var previous) && previous.Visible;
        var previousX = previous.X;
        var previousY = previous.Y;
        var sizeChanged = (width is { } wantedWidth
                           && (styles.Width.PointValue is not { } currentWidth || MathF.Abs(currentWidth - wantedWidth) > 0.01f))
                          || (height is { } wantedHeight
                              && (styles.Height.PointValue is not { } currentHeight
                                  || MathF.Abs(currentHeight - wantedHeight)
                                  > 0.01f));

        if (previousVisible != visible
            || MathF.Abs(previousX - x) > 0.01f
            || MathF.Abs(previousY - y) > 0.01f
            || !_widgetPlacement.ContainsKey(key)
            || sizeChanged
            || styles.Display != (visible ? baseDisplay : Display.None)
            || styles.Position != Position.Absolute
            || styles.Left.PointValue is not { } currentLeft
            || MathF.Abs(currentLeft - x) > 0.01f
            || styles.Top.PointValue is not { } currentTop
            || MathF.Abs(currentTop - y) > 0.01f)
        {
            var next = styles with
            {
                Position = Position.Absolute,
                Left = x,
                Top = y,
                Display = visible ? baseDisplay : Display.None,
            };
            if (width is { } w)
                next = next with { Width = w };
            if (height is { } h)
                next = next with { Height = h };

            if (isZone)
            {
                next = next with { ZIndex = null };
            }

            if (!next.Equals(styles))
            {
                view.Styles = next;
                changed = true;
            }

            _widgetPlacement[key] = (visible, x, y);
        }

        return changed;
    }

    private bool HideWidget(Component view)
    {
        var styles = view.Styles;
        if (!_widgetPlacement.TryGetValue(view, out var placement))
            placement = (false, 0f, 0f);

        if (styles.Display == Display.None && !placement.Visible)
            return false;
        _widgetPlacement[view] = (false, placement.X, placement.Y);

        if (styles.Display == Display.None)
            return false;
        view.Styles = styles with { Display = Display.None };

        return true;
    }

    private static LineLayout? LayoutLine(List<LineLayout> lines, int viewLine)
    {
        if (lines.Count == 0)
            return null;
        var index = viewLine - lines[0].ViewLine;

        return index >= 0 && index < lines.Count ? lines[index] : null;
    }

    private static LineLayout? FindLine(List<LineLayout> lines, TextPosition point)
    {
        foreach (var line in lines)
        {
            if (line.Contains(point))
                return line;
        }

        return null;
    }

    private static RowSegment RowSegmentFor(ViewLines viewLines, int viewLine)
    {
        var line = viewLines.GetViewLine(viewLine);
        var info = viewLines.SegmentInfo(line);

        return new RowSegment(
            viewLine,
            line.Row,
            info.Columns.Start,
            info.Columns.End,
            info.StartVisibleColumn,
            info.Indent,
            info.IsLast
        );
    }

    private static (float From, float To)? DecorationXRange(LineLayout line, TextPosition start, TextPosition end)
    {
        if (line.Row < start.Row || line.Row > end.Row)
            return null;
        var fromCol = line.Row == start.Row ? start.Column : 0;
        var toCol = line.Row == end.Row ? end.Column : int.MaxValue;

        if (toCol < line.ColumnStart || fromCol > line.ColumnEnd)
            return null;
        if (fromCol == toCol && !(line.ColumnStart <= fromCol && fromCol <= line.ColumnEnd))
            return null;
        var from = line.XForColumn(Math.Max(fromCol, line.ColumnStart));
        var to = toCol > line.ColumnEnd ? line.Width() : line.XForColumn(toCol);

        return (from, Math.Max(to, from));
    }

    private LineLayout BuildLineLayout(
        BufferSnapshot snapshot,
        RowSegment segment,
        int tabSize,
        TextMetrics metrics,
        Color foreground,
        IReadOnlyList<(TextPosition Start, TextPosition End, Decoration Decoration)> decorations,
        bool includeInjections
    )
    {
        var rowText = snapshot.Rope.Line(segment.Row);
        var columnStart = segment.ColumnStart;
        var columnEnd = Math.Max(segment.ColumnStart, segment.ColumnEnd);
        var sliceStart = Math.Clamp(columnStart, 0, rowText.Length);
        var sliceEnd = Math.Clamp(columnEnd, 0, rowText.Length);

        // Injections on this row.
        var injections = new List<(int Column, bool After, InjectedText Text)>();

        if (includeInjections)
        {
            foreach (var (start, end, decoration) in decorations)
            {
                if (start.Row == segment.Row && decoration.Options.Before is { } before)
                    injections.Add((start.Column, false, before));
                if (end.Row == segment.Row && decoration.Options.After is { } after)
                    injections.Add((end.Column, true, after));
            }

            injections.Sort((a, b) => a.Column.CompareTo(b.Column));
        }

        var builder = new StringBuilder(sliceEnd - sliceStart + 8);
        var columnOffsets = new int[columnEnd - columnStart + 1];
        var injected = new List<InjectedGeom>();
        var injectionIndex = 0;

        int InjectAt(int column)
        {
            var first = injectionIndex;
            while (injectionIndex < injections.Count && injections[injectionIndex].Column <= column)
                injectionIndex++;
            var positionBefore = builder.Length;
            var hasAfter = false;

            foreach (var isAfter in new[] { true, false })
            {
                for (var i = first; i < injectionIndex; i++)
                {
                    var injection = injections[i];

                    if (injection.Column != column || injection.After != isAfter)
                        continue;
                    hasAfter |= injection.After;
                    var start = builder.Length;
                    builder.Append(injection.Text.Content);
                    injected.Add(new InjectedGeom(start, builder.Length, injection.Text.Style, injection.Text.Background));
                }
            }

            return hasAfter ? positionBefore : builder.Length;
        }

        var column = columnStart;
        var visibleColumn = segment.StartVisibleColumn;
        var index = sliceStart;

        while (index < sliceEnd)
        {
            var position = InjectAt(column);
            columnOffsets[Math.Clamp(column - columnStart, 0, columnOffsets.Length - 1)] = position;
            var units = 1;
            if (char.IsHighSurrogate(rowText[index]) && index + 1 < sliceEnd && char.IsLowSurrogate(rowText[index + 1]))
                units = 2;
            for (var u = 1; u < units; u++)
                columnOffsets[Math.Clamp(column + u - columnStart, 0, columnOffsets.Length - 1)] = position;

            if (rowText[index] == '\t' && units == 1)
            {
                var spaces = tabSize - visibleColumn % tabSize;
                if (spaces <= 0)
                    spaces = tabSize;
                builder.Append(' ', spaces);
                visibleColumn += spaces;
            }
            else
            {
                builder.Append(rowText, index, units);
                visibleColumn += 1;
            }

            index += units;
            column += units;
        }

        int endPosition;

        if (segment.IsLastSegment || column >= columnEnd)
        {
            endPosition = InjectAt(columnEnd);
        }
        else
        {
            endPosition = builder.Length;
        }

        for (var c = column; c <= columnEnd; c++)
            columnOffsets[Math.Clamp(c - columnStart, 0, columnOffsets.Length - 1)] = endPosition;
        if (columnOffsets.Length > 0)
            columnOffsets[^1] = endPosition;
        var displayText = builder.ToString();
        var displayLength = displayText.Length;

        int ToDisplay(int rowColumn)
        {
            if (rowColumn >= columnEnd)
                return displayLength;
            if (rowColumn <= columnStart)
                return 0;

            return columnOffsets[Math.Clamp(rowColumn - columnStart, 0, columnOffsets.Length - 1)];
        }

        // Syntax token spans in row columns.
        var baseSpans = new List<(OffsetRange Range, TokenStyle Style)>();
        var tokens = _model.Tokenization?.TokensAt(segment.Row);

        if (tokens is not null)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                var start = Math.Clamp(tokens[i].Start, 0, rowText.Length);
                var end = i + 1 < tokens.Count ? Math.Clamp(tokens[i + 1].Start, 0, rowText.Length) : rowText.Length;

                if (end <= start)
                    continue;
                var type = tokens[i].Type;

                if (type.Length == 0)
                    continue;
                baseSpans.Add((new OffsetRange(start, end), _theme.StyleFor(type)));
            }
        }

        // Decoration text styles override syntax colors.
        var decorationSpans = new List<(OffsetRange Range, TokenStyle Style)>();

        if (includeInjections)
        {
            foreach (var (start, end, decoration) in decorations)
            {
                if (decoration.Options.Text is not { } style)
                    continue;
                if (start.Row > segment.Row || end.Row < segment.Row)
                    continue;
                var from = start.Row == segment.Row ? Math.Clamp(start.Column, 0, rowText.Length) : 0;
                var to = end.Row == segment.Row ? Math.Clamp(end.Column, 0, rowText.Length) : rowText.Length;
                if (to > from)
                    decorationSpans.Add((new OffsetRange(from, to), style));
            }
        }

        var rowStyled = decorationSpans.Count == 0 ? baseSpans : OverlayStyles(baseSpans, decorationSpans);
        var styled = new List<(int Start, int End, TokenStyle Style)>();

        foreach (var (range, style) in rowStyled)
        {
            var start = ToDisplay(range.Start);
            var end = ToDisplay(range.End);
            if (end > start)
                styled.Add((start, end, style));
        }

        // Runs split at every span boundary.
        var boundsSet = new SortedSet<int> { 0, displayLength };

        foreach (var (start, end, _) in styled)
        {
            boundsSet.Add(start);
            boundsSet.Add(end);
        }

        foreach (var injection in injected)
        {
            boundsSet.Add(injection.Start);
            boundsSet.Add(injection.End);
        }

        var bounds = boundsSet.ToList();
        var runs = new List<TextRun>();

        for (var i = 0; i + 1 < bounds.Count; i++)
        {
            var start = bounds[i];
            var end = bounds[i + 1];

            if (start >= end || end > displayLength)
                continue;
            TokenStyle? style = null;

            foreach (var injection in injected)
            {
                if (injection.Start <= start && end <= injection.End)
                {
                    style = injection.Style;

                    break;
                }
            }

            if (style is null)
            {
                for (var s = styled.Count - 1; s >= 0; s--)
                {
                    if (styled[s].Start <= start && end <= styled[s].End)
                    {
                        style = styled[s].Style;

                        break;
                    }
                }
            }

            var runStyle = style ?? default;
            if (runs.Count > 0 && runs[^1].End == start && runs[^1].Style == runStyle)
                runs[^1] = runs[^1] with { End = end };
            else
                runs.Add(new TextRun(start, end, runStyle));
        }

        var ascii = true;

        foreach (var ch in displayText)
        {
            if (ch >= 128)
            {
                ascii = false;

                break;
            }
        }

        return new LineLayout
        {
            ViewLine = segment.ViewLine,
            Row = segment.Row,
            ColumnStart = columnStart,
            ColumnEnd = columnEnd,
            IsLastSegment = segment.IsLastSegment,
            Indent = segment.Indent,
            IndentX = metrics.EmWidth * segment.Indent,
            DisplayText = displayText,
            ColumnDisplayIndex = columnOffsets,
            Ascii = ascii,
            EmWidth = metrics.EmWidth,
            FontMetrics = metrics.FontMetrics,
            Runs = runs,
            Injected = injected,
        };
    }

    private static List<(OffsetRange Range, TokenStyle Style)> OverlayStyles(
        List<(OffsetRange Range, TokenStyle Style)> baseSpans,
        List<(OffsetRange Range, TokenStyle Style)> topSpans
    )
    {
        var bounds = new SortedSet<int>();

        foreach (var (range, _) in baseSpans)
        {
            bounds.Add(range.Start);
            bounds.Add(range.End);
        }

        foreach (var (range, _) in topSpans)
        {
            bounds.Add(range.Start);
            bounds.Add(range.End);
        }

        var sorted = bounds.ToList();
        var result = new List<(OffsetRange Range, TokenStyle Style)>();

        for (var i = 0; i + 1 < sorted.Count; i++)
        {
            var start = sorted[i];
            var end = sorted[i + 1];
            TokenStyle? baseStyle = null;

            for (var b = baseSpans.Count - 1; b >= 0; b--)
            {
                if (baseSpans[b].Range.Start <= start && end <= baseSpans[b].Range.End)
                {
                    baseStyle = baseSpans[b].Style;

                    break;
                }
            }

            TokenStyle? topStyle = null;

            for (var t = topSpans.Count - 1; t >= 0; t--)
            {
                if (topSpans[t].Range.Start <= start && end <= topSpans[t].Range.End)
                {
                    topStyle = topSpans[t].Style;

                    break;
                }
            }

            TokenStyle style;

            if (baseStyle is null && topStyle is null)
                continue;

            if (topStyle is null)
                style = baseStyle!.Value;
            else if (baseStyle is null)
                style = topStyle.Value;
            else
            {
                var b = baseStyle.Value;
                var t = topStyle.Value;
                style = new TokenStyle
                {
                    Foreground = t.Foreground ?? b.Foreground,
                    Bold = b.Bold || t.Bold,
                    Italic = b.Italic || t.Italic,
                    Underline = b.Underline || t.Underline,
                    Strikethrough = b.Strikethrough || t.Strikethrough,
                };
            }

            if (result.Count > 0 && result[^1].Range.End == start && result[^1].Style == style)
                result[^1] = (new OffsetRange(result[^1].Range.Start, end), style);
            else
                result.Add((new OffsetRange(start, end), style));
        }

        return result;
    }

    private List<MinimapBlock> MinimapBlocksFor(
        ViewLines viewLines,
        BufferSnapshot snapshot,
        EditorTheme theme,
        int first,
        int last,
        int tabSize,
        EditorOptions options,
        float scale
    )
    {
        var mline = 2f * scale;
        var maxColumn = options.Minimap.MaxColumn;
        var foreground = WithAlpha(theme.Colors.Foreground, 0.6f);
        var blocks = new List<MinimapBlock>();
        var tokenization = _model.Tokenization;
        var rope = snapshot.Rope;

        for (var viewLine = first; viewLine <= last; viewLine++)
        {
            var segment = RowSegmentFor(viewLines, viewLine);
            var rowText = rope.Line(segment.Row);
            var sliceStart = Math.Clamp(segment.ColumnStart, 0, rowText.Length);
            var sliceEnd = Math.Clamp(segment.ColumnEnd, 0, rowText.Length);
            var y = mline * (viewLine - first);
            var column = segment.Indent + (segment.ColumnStart > 0 ? 0 : segment.StartVisibleColumn);
            var tokens = tokenization?.TokensAt(segment.Row);
            var tokenIndex = 0;
            int? runStart = null;
            int? runEnd = null;
            Color runColor = foreground;

            void Flush()
            {
                if (runStart is { } start && runEnd is { } end)
                {
                    start = Math.Min(start, maxColumn);
                    end = Math.Min(end, maxColumn);

                    if (end > start)
                    {
                        blocks.Add(
                            new MinimapBlock(
                                start * scale,
                                y,
                                (end - start) * scale,
                                mline * 0.8f,
                                runColor
                            )
                        );
                    }
                }

                runStart = null;
                runEnd = null;
            }

            var i = sliceStart;
            var modelVisible = segment.StartVisibleColumn;

            while (i < sliceEnd)
            {
                if (column >= maxColumn)
                    break;
                int units = 1;
                if (char.IsHighSurrogate(rowText[i]) && i + 1 < sliceEnd && char.IsLowSurrogate(rowText[i + 1]))
                    units = 2;
                var ch = rowText[i];
                var width = ch == '\t' && units == 1
                    ? Math.Max(1, tabSize - modelVisible % tabSize)
                    : 1;
                if (ch == '\t' && units == 1)
                    modelVisible += width;
                else
                    modelVisible += 1;

                if (char.IsWhiteSpace(ch) || ch == '\t')
                {
                    Flush();
                }
                else
                {
                    var color = foreground;

                    if (tokens is not null && tokens.Count > 0)
                    {
                        while (tokenIndex + 1 < tokens.Count && tokens[tokenIndex + 1].Start <= i)
                            tokenIndex++;
                        while (tokenIndex > 0 && tokens[tokenIndex].Start > i)
                            tokenIndex--;
                        var token = tokens[tokenIndex];

                        if (token.Start <= i && token.Type.Length > 0)
                        {
                            var style = theme.StyleFor(token.Type);
                            if (style.Foreground is { } fg)
                                color = WithAlpha(fg, 0.75f);
                        }
                    }

                    if (runStart is not null && runEnd == column && runColor == color)
                    {
                        runEnd = column + width;
                    }
                    else
                    {
                        Flush();
                        runStart = column;
                        runEnd = column + width;
                        runColor = color;
                    }
                }

                column += width;
                i += units;
            }

            Flush();
        }

        return blocks;
    }

    private static (float X, float Width) RulerLane(OverviewRulerLane lane, EditorRect track, float third) => lane switch
    {
        OverviewRulerLane.Left => (track.X, third),
        OverviewRulerLane.Center => (track.X + third, third),
        OverviewRulerLane.Right => (track.X + third * 2, third),
        _ => (track.X, track.Width),
    };

    public static Color WithAlpha(Color color, float alpha) =>
        new(color.R, color.G, color.B, (byte)Math.Clamp(MathF.Round(color.A * alpha), 0, 255));
}
