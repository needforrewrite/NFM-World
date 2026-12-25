namespace NFMWorld.Reactor.CodeEditing;

internal enum WordCharClass
{
    Regular,
    Whitespace,
    WordSeparator,
}

/// <summary>Monaco <c>WordCharacterClassifier</c>.</summary>
internal sealed class WordClassifier
{
    private readonly WordCharClass[] _ascii = new WordCharClass[256];
    private readonly Dictionary<char, WordCharClass> _other = [];

    public WordClassifier(string wordSeparators)
    {
        Array.Fill(_ascii, WordCharClass.Regular);
        foreach (var c in wordSeparators)
            Set(c, WordCharClass.WordSeparator);
        Set(' ', WordCharClass.Whitespace);
        Set('\t', WordCharClass.Whitespace);
    }

    private void Set(char c, WordCharClass cls)
    {
        if (c < 256)
            _ascii[c] = cls;
        else
            _other[c] = cls;
    }

    public WordCharClass Get(char c)
    {
        if (c < 256)
            return _ascii[c];

        return _other.TryGetValue(c, out var cls) ? cls : WordCharClass.Regular;
    }
}

internal enum WordType
{
    None,
    Regular,
    Separator,
}

/// <summary>Which word boundaries word navigation stops at (Monaco <c>WordNavigationType</c>).</summary>
public enum WordNavigationType
{
    /// <summary>Stop at word starts.</summary>
    WordStart,
    /// <summary>Stop at word starts, skipping single separators glued to a word.</summary>
    WordStartFast,
    /// <summary>Stop at word ends.</summary>
    WordEnd,
    /// <summary>Stop at starts of non-separator words, using the default separators.</summary>
    WordAccessibility,
}

internal readonly record struct FoundWord(int Start, int End, WordType WordType, WordCharClass NextCharClass);

internal sealed class DeleteWordContext(
    WordClassifier classifier,
    ICursorModel model,
    Selection selection,
    bool whitespaceHeuristics)
{
    public WordClassifier Classifier { get; } = classifier;
    public ICursorModel Model { get; } = model;
    public Selection Selection { get; } = selection;
    public bool WhitespaceHeuristics { get; } = whitespaceHeuristics;
}

/// <summary>Word navigation and word deletion.</summary>
public static class Word
{
    private static FoundWord? FindPreviousWordOnLine(WordClassifier classifier, ICursorModel model, TextPosition position) =>
        DoFindPreviousWordOnLine(CursorModelHelpers.LineUnits(model, position.Row), classifier, position.Column);

    private static FoundWord? DoFindPreviousWordOnLine(string line, WordClassifier classifier, int column)
    {
        var wordType = WordType.None;
        var chIndex = Math.Min(column, line.Length) - 1;

        while (chIndex >= 0)
        {
            var chClass = classifier.Get(line[chIndex]);
            var next = chIndex + 1;

            switch (chClass)
            {
                case WordCharClass.Regular:

                    if (wordType == WordType.Separator)
                        return CreateWord(wordType, chClass, next, FindEndOfWord(line, classifier, wordType, next));
                    wordType = WordType.Regular;

                    break;
                case WordCharClass.WordSeparator:

                    if (wordType == WordType.Regular)
                        return CreateWord(wordType, chClass, next, FindEndOfWord(line, classifier, wordType, next));
                    wordType = WordType.Separator;

                    break;
                case WordCharClass.Whitespace:

                    if (wordType != WordType.None)
                        return CreateWord(wordType, chClass, next, FindEndOfWord(line, classifier, wordType, next));

                    break;
            }

            chIndex--;
        }

        if (wordType != WordType.None)
            return CreateWord(wordType, WordCharClass.Whitespace, 0, FindEndOfWord(line, classifier, wordType, 0));

        return null;
    }

    private static FoundWord CreateWord(WordType wordType, WordCharClass nextCharClass, int start, int end) =>
        new(start, end, wordType, nextCharClass);

    private static int FindEndOfWord(string line, WordClassifier classifier, WordType wordType, int startIndex)
    {
        for (var chIndex = startIndex; chIndex < line.Length; chIndex++)
        {
            var chClass = classifier.Get(line[chIndex]);

            if (chClass == WordCharClass.Whitespace
                || (wordType == WordType.Regular && chClass == WordCharClass.WordSeparator)
                || (wordType == WordType.Separator && chClass == WordCharClass.Regular))
                return chIndex;
        }

        return line.Length;
    }

    private static FoundWord? FindNextWordOnLine(WordClassifier classifier, ICursorModel model, TextPosition position) =>
        DoFindNextWordOnLine(CursorModelHelpers.LineUnits(model, position.Row), classifier, position.Column);

    private static FoundWord? DoFindNextWordOnLine(string line, WordClassifier classifier, int column)
    {
        var wordType = WordType.None;
        var len = line.Length;

        for (var chIndex = column; chIndex < len; chIndex++)
        {
            var chClass = classifier.Get(line[chIndex]);
            FoundWord Make(WordType type) => new(
                FindStartOfWord(line, classifier, type, chIndex - 1),
                chIndex,
                type,
                chClass
            );

            switch (chClass)
            {
                case WordCharClass.Regular:

                    if (wordType == WordType.Separator)
                        return Make(wordType);
                    wordType = WordType.Regular;

                    break;
                case WordCharClass.WordSeparator:

                    if (wordType == WordType.Regular)
                        return Make(wordType);
                    wordType = WordType.Separator;

                    break;
                case WordCharClass.Whitespace:

                    if (wordType != WordType.None)
                        return Make(wordType);

                    break;
            }
        }

        if (wordType != WordType.None)
            return new FoundWord(
                FindStartOfWord(line, classifier, wordType, len - 1),
                len,
                wordType,
                WordCharClass.Whitespace
            );

        return null;
    }

    private static int FindStartOfWord(string line, WordClassifier classifier, WordType wordType, int startIndex)
    {
        var chIndex = startIndex;

        while (chIndex >= 0)
        {
            var chClass = classifier.Get(line[chIndex]);

            if (chClass == WordCharClass.Whitespace
                || (wordType == WordType.Regular && chClass == WordCharClass.WordSeparator)
                || (wordType == WordType.Separator && chClass == WordCharClass.Regular))
                return chIndex + 1;
            chIndex--;
        }

        return 0;
    }

    internal static TextPosition MoveWordLeft(
        WordClassifier classifier,
        ICursorModel model,
        TextPosition position,
        WordNavigationType nav,
        bool hasMulticursor
    )
    {
        var row = position.Row;
        var column = position.Column;

        if (column == 0 && row > 0)
        {
            row--;
            column = model.LineMaxColumn(row);
        }

        var prev = FindPreviousWordOnLine(classifier, model, new TextPosition(row, column));

        switch (nav)
        {
            case WordNavigationType.WordStart:

                return new TextPosition(row, prev?.Start ?? 0);
            case WordNavigationType.WordStartFast:

                if (prev is { } w
                    && !hasMulticursor
                    && w.WordType == WordType.Separator
                    && w.End - w.Start == 1
                    && w.NextCharClass == WordCharClass.Regular)
                {
                    prev = FindPreviousWordOnLine(classifier, model, new TextPosition(row, w.Start));
                }

                return new TextPosition(row, prev?.Start ?? 0);
            case WordNavigationType.WordAccessibility:
                while (prev is { } wa && wa.WordType == WordType.Separator)
                    prev = FindPreviousWordOnLine(classifier, model, new TextPosition(row, wa.Start));

                return new TextPosition(row, prev?.Start ?? 0);
            default:
                if (prev is { } we && column <= we.End)
                    prev = FindPreviousWordOnLine(classifier, model, new TextPosition(row, we.Start));

                return new TextPosition(row, prev?.End ?? 0);
        }
    }

    private static bool IsLowerAsciiLetter(char c) => c >= 'a' && c <= 'z';
    private static bool IsUpperAsciiLetter(char c) => c >= 'A' && c <= 'Z';
    private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';
    private const char Underline = '_';
    private const char Dash = '-';

    private static TextPosition MoveWordPartLeftOnly(ICursorModel model, TextPosition position)
    {
        var row = position.Row;

        if (position.Column == 0)
            return row > 0 ? new TextPosition(row - 1, model.LineMaxColumn(row - 1)) : position;
        var line = CursorModelHelpers.LineUnits(model, row);
        var len = line.Length;
        var column = Math.Min(position.Column, len);

        for (var c = column - 1; c >= 1; c--)
        {
            var left = line[c - 1];
            var right = line[c];

            if (left == Underline && right != Underline)
                return new TextPosition(row, c);
            if (left == Dash && right != Dash)
                return new TextPosition(row, c);
            if ((IsLowerAsciiLetter(left) || IsAsciiDigit(left)) && IsUpperAsciiLetter(right))
                return new TextPosition(row, c);

            if (IsUpperAsciiLetter(left) && IsUpperAsciiLetter(right) && c + 1 < len)
            {
                var rightRight = line[c + 1];

                if (IsLowerAsciiLetter(rightRight) || IsAsciiDigit(rightRight))
                    return new TextPosition(row, c);
            }
        }

        return new TextPosition(row, 0);
    }

    internal static TextPosition MoveWordRight(
        WordClassifier classifier,
        ICursorModel model,
        TextPosition position,
        WordNavigationType nav
    )
    {
        var row = position.Row;
        var column = position.Column;
        var movedDown = false;

        if (column == model.LineMaxColumn(row) && row < CursorModelHelpers.LastRow(model))
        {
            movedDown = true;
            row++;
            column = 0;
        }

        var next = FindNextWordOnLine(classifier, model, new TextPosition(row, column));

        switch (nav)
        {
            case WordNavigationType.WordEnd:

                if (next is { } w
                    && w.WordType == WordType.Separator
                    && w.End - w.Start == 1
                    && w.NextCharClass == WordCharClass.Regular)
                {
                    next = FindNextWordOnLine(classifier, model, new TextPosition(row, w.End));
                }

                column = next?.End ?? model.LineMaxColumn(row);

                break;
            case WordNavigationType.WordAccessibility:
            {
                var current = movedDown ? -1 : column;
                while (next is { } wb && (wb.WordType == WordType.Separator || wb.Start <= current))
                    next = FindNextWordOnLine(classifier, model, new TextPosition(row, wb.End));
                column = next?.Start ?? model.LineMaxColumn(row);

                break;
            }
            default:
                if (next is { } wn && !movedDown && column >= wn.Start)
                    next = FindNextWordOnLine(classifier, model, new TextPosition(row, wn.End));
                column = next?.Start ?? model.LineMaxColumn(row);

                break;
        }

        return new TextPosition(row, column);
    }

    private static TextPosition MoveWordPartRightOnly(ICursorModel model, TextPosition position)
    {
        var row = position.Row;
        var maxColumn = model.LineMaxColumn(row);

        if (position.Column == maxColumn)
            return row < CursorModelHelpers.LastRow(model) ? new TextPosition(row + 1, 0) : position;
        var line = CursorModelHelpers.LineUnits(model, row);
        var len = line.Length;

        for (var c = position.Column + 1; c < len; c++)
        {
            var left = line[c - 1];
            var right = line[c];

            if (left != Underline && right == Underline)
                return new TextPosition(row, c);
            if (left != Dash && right == Dash)
                return new TextPosition(row, c);
            if ((IsLowerAsciiLetter(left) || IsAsciiDigit(left)) && IsUpperAsciiLetter(right))
                return new TextPosition(row, c);

            if (IsUpperAsciiLetter(left) && IsUpperAsciiLetter(right) && c + 1 < len)
            {
                var rightRight = line[c + 1];

                if (IsLowerAsciiLetter(rightRight) || IsAsciiDigit(rightRight))
                    return new TextPosition(row, c);
            }
        }

        return new TextPosition(row, maxColumn);
    }

    internal static TextPosition MoveWordPartLeft(
        WordClassifier classifier,
        ICursorModel model,
        TextPosition position,
        bool hasMulticursor
    )
    {
        var candidates = new[]
        {
            MoveWordLeft(classifier, model, position, WordNavigationType.WordStart, hasMulticursor),
            MoveWordLeft(classifier, model, position, WordNavigationType.WordEnd, hasMulticursor),
            MoveWordPartLeftOnly(model, position),
        };

        return candidates.Max();
    }

    internal static TextPosition MoveWordPartRight(
        WordClassifier classifier,
        ICursorModel model,
        TextPosition position
    )
    {
        var candidates = new[]
        {
            MoveWordRight(classifier, model, position, WordNavigationType.WordStart),
            MoveWordRight(classifier, model, position, WordNavigationType.WordEnd),
            MoveWordPartRightOnly(model, position),
        };

        return candidates.Min();
    }

    private static TextRange? DeleteWordLeftWhitespace(ICursorModel model, TextPosition position)
    {
        var line = CursorModelHelpers.LineUnits(model, position.Row);
        var startIndex = position.Column - 1;
        var lastNonWhitespace = startIndex < 0
            ? -1
            : Strings.LastNonWhitespaceIndex(line, startIndex) ?? -1;

        if (lastNonWhitespace + 1 < startIndex)
            return new TextRange(new TextPosition(position.Row, lastNonWhitespace + 1), position);

        return null;
    }

    internal static TextRange? DeleteWordLeftRange(DeleteWordContext ctx, WordNavigationType nav)
    {
        var model = ctx.Model;

        if (!ctx.Selection.IsEmpty)
            return ctx.Selection.Range;
        var position = ctx.Selection.Head;
        var row = position.Row;
        var column = position.Column;

        if (row == 0 && column == 0)
            return null;
        if (ctx.WhitespaceHeuristics && DeleteWordLeftWhitespace(model, position) is { } r)
            return r;
        var prev = FindPreviousWordOnLine(ctx.Classifier, model, position);
        if (nav != WordNavigationType.WordStart && prev is { } w0 && column <= w0.End)
            prev = FindPreviousWordOnLine(ctx.Classifier, model, new TextPosition(row, w0.Start));

        if (prev is { } w)
        {
            column = nav == WordNavigationType.WordStart ? w.Start : w.End;
        }
        else if (column > 0)
        {
            column = 0;
        }
        else
        {
            row--;
            column = model.LineMaxColumn(row);
        }

        return new TextRange(new TextPosition(row, column), position);
    }

    private static TextRange? DeleteWordRightWhitespace(ICursorModel model, TextPosition position)
    {
        var line = CursorModelHelpers.LineUnits(model, position.Row);
        var startIndex = position.Column;
        var firstNonWhitespace = line.Length;

        for (var i = startIndex; i < line.Length; i++)
        {
            if (line[i] != ' ' && line[i] != '\t')
            {
                firstNonWhitespace = i;

                break;
            }
        }

        if (startIndex < firstNonWhitespace)
            return new TextRange(position, new TextPosition(position.Row, firstNonWhitespace));

        return null;
    }

    internal static TextRange? DeleteWordRightRange(DeleteWordContext ctx, WordNavigationType nav)
    {
        var model = ctx.Model;

        if (!ctx.Selection.IsEmpty)
            return ctx.Selection.Range;
        var position = ctx.Selection.Head;
        var row = position.Row;
        var column = position.Column;
        var lastRow = CursorModelHelpers.LastRow(model);
        var maxColumn = model.LineMaxColumn(row);

        if (row == lastRow && column == maxColumn)
            return null;
        if (ctx.WhitespaceHeuristics && DeleteWordRightWhitespace(model, position) is { } r)
            return r;
        var next = FindNextWordOnLine(ctx.Classifier, model, position);
        if (nav != WordNavigationType.WordEnd && next is { } w0 && column >= w0.Start)
            next = FindNextWordOnLine(ctx.Classifier, model, new TextPosition(row, w0.End));

        if (next is { } w)
        {
            column = nav == WordNavigationType.WordEnd ? w.End : w.Start;
        }
        else if (column < maxColumn || row == lastRow)
        {
            column = maxColumn;
        }
        else
        {
            row++;
            var n = FindNextWordOnLine(ctx.Classifier, model, new TextPosition(row, 0));
            column = n?.Start ?? model.LineMaxColumn(row);
        }

        var other = new TextPosition(row, column);

        return new TextRange(
            position<other ? position : other,
            position> other ? position : other
        );
    }

    internal static TextRange? DeleteWordPartLeftRange(DeleteWordContext ctx)
    {
        var candidates = new List<TextRange>();
        if (DeleteWordLeftRange(ctx, WordNavigationType.WordStart) is { } a)
            candidates.Add(a);
        if (DeleteWordLeftRange(ctx, WordNavigationType.WordEnd) is { } b)
            candidates.Add(b);

        if (ctx.Selection.IsEmpty)
        {
            var pos = ctx.Selection.Head;
            var to = MoveWordPartLeftOnly(ctx.Model, pos);
            candidates.Add(new TextRange(pos<to ? pos : to, pos> to ? pos : to));
        }
        else
        {
            candidates.Add(ctx.Selection.Range);
        }

        candidates.Sort((x, y) =>
            {
                var c = x.End.CompareTo(y.End);

                return c != 0 ? c : x.Start.CompareTo(y.Start);
            }
        );

        return candidates.Count > 2 ? candidates[2] : null;
    }

    internal static TextRange? DeleteWordPartRightRange(DeleteWordContext ctx)
    {
        var candidates = new List<TextRange>();
        if (DeleteWordRightRange(ctx, WordNavigationType.WordStart) is { } a)
            candidates.Add(a);
        if (DeleteWordRightRange(ctx, WordNavigationType.WordEnd) is { } b)
            candidates.Add(b);

        if (ctx.Selection.IsEmpty)
        {
            var pos = ctx.Selection.Head;
            var to = MoveWordPartRightOnly(ctx.Model, pos);
            candidates.Add(new TextRange(pos<to ? pos : to, pos> to ? pos : to));
        }
        else
        {
            candidates.Add(ctx.Selection.Range);
        }

        candidates.Sort((x, y) =>
            {
                var c = x.Start.CompareTo(y.Start);

                return c != 0 ? c : x.End.CompareTo(y.End);
            }
        );

        return candidates.Count > 0 ? candidates[0] : null;
    }

    private static bool IsWs(string line, int index) =>
        index >= 0 && index < line.Length && (line[index] == ' ' || line[index] == '\t');

    internal static TextRange DeleteInsideWordRange(
        WordClassifier classifier,
        ICursorModel model,
        Selection selection,
        bool onlyWord
    )
    {
        if (!selection.IsEmpty)
            return selection.Range;
        var position = selection.Head;
        var line = CursorModelHelpers.LineUnits(model, position.Row);
        var len = line.Length;
        var row = position.Row;
        var col = position.Column;

        if (len > 0)
        {
            var left = Math.Max(col - 1, 0);
            var right = Math.Min(col, len - 1);

            if (IsWs(line, left) && IsWs(line, right))
            {
                while (left > 0 && IsWs(line, left - 1))
                    left--;
                while (right + 1 < len && IsWs(line, right + 1))
                    right++;

                return new TextRange(
                    new TextPosition(row, left),
                    new TextPosition(row, right + 1)
                );
            }
        }

        if (len == 0)
        {
            if (row > 0)
                return new TextRange(new TextPosition(row - 1, model.LineMaxColumn(row - 1)), new TextPosition(row, 0));
            if (row < CursorModelHelpers.LastRow(model))
                return new TextRange(new TextPosition(row, 0), new TextPosition(row + 1, 0));

            return new TextRange(new TextPosition(row, 0), new TextPosition(row, 0));
        }

        var column = position.Column;
        TextRange WithPosition(int start, int end) => new(
            new TextPosition(row, Math.Min(start, column)),
            new TextPosition(row, Math.Max(end, column))
        );

        TextRange DeleteWordAndAdjacentWhitespace(FoundWord w)
        {
            var start = w.Start;
            var end = w.End;

            if (onlyWord)
                return WithPosition(start, end);
            var expandedToTheRight = false;

            while (end < len && IsWs(line, end))
            {
                expandedToTheRight = true;
                end++;
            }

            if (!expandedToTheRight)
            {
                while (start > 0 && IsWs(line, start - 1))
                    start--;
            }

            return WithPosition(start, end);
        }

        var prev = DoFindPreviousWordOnLine(line, classifier, column);

        if (prev is { } pw && pw.Start <= column && column <= pw.End)
            return DeleteWordAndAdjacentWhitespace(pw);
        var next = DoFindNextWordOnLine(line, classifier, column);

        if (next is { } nw && nw.Start <= column && column <= nw.End)
            return DeleteWordAndAdjacentWhitespace(nw);

        return (prev, next) switch
        {
            (FoundWord p, FoundWord n) => WithPosition(p.End, n.Start),
            (FoundWord p, null) => WithPosition(p.Start, p.End),
            (null, FoundWord n) => WithPosition(n.Start, n.End),
            _ => WithPosition(0, len),
        };
    }

    private static (FoundWord? Prev, FoundWord? Next) WordRanges(
        WordClassifier classifier,
        ICursorModel model,
        TextPosition position
    ) =>
        (FindPreviousWordOnLine(classifier, model, position), FindNextWordOnLine(classifier, model, position));

    /// <summary>Monaco <c>WordOperations.word</c>: the cursor state after selecting or extending a word.</summary>
    internal static SingleCursorState WordSelection(
        CursorConfig config,
        ICursorModel model,
        SingleCursorState cursor,
        bool inSelectionMode,
        TextPosition position
    )
    {
        var classifier = new WordClassifier(config.WordSeparators);
        var (prevWord, nextWord) = WordRanges(classifier, model, position);
        var col = position.Column;
        var row = position.Row;

        if (!inSelectionMode)
        {
            FoundWord? Touching(FoundWord? w)
            {
                if (w is not { } fw)
                    return null;

                return fw.WordType switch
                {
                    WordType.Regular => fw.Start <= col && col <= fw.End ? fw : null,
                    WordType.Separator => fw.Start <= col && col < fw.End ? fw : null,
                    _ => null,
                };
            }

            var chosen = Touching(prevWord) is { WordType: WordType.Regular } p1 ? p1
                : Touching(prevWord) is { WordType: WordType.Separator } p2 ? p2
                : Touching(nextWord) is { WordType: WordType.Regular } p3 ? p3
                : Touching(nextWord) is { WordType: WordType.Separator } p4 ? p4
                : (FoundWord?)null;
            int startColumn, endColumn;

            if (chosen is { } w)
            {
                startColumn = w.Start;
                endColumn = w.End;
            }
            else
            {
                startColumn = prevWord?.End ?? 0;
                endColumn = nextWord?.Start ?? model.LineMaxColumn(row);
            }

            return new SingleCursorState
            {
                SelectionStart = new TextRange(new TextPosition(row, startColumn), new TextPosition(row, endColumn)),
                SelectionStartKind = SelectionStartKind.Word,
                Position = new TextPosition(row, endColumn),
            };
        }

        FoundWord? Inside(FoundWord? w) =>
            w is { } fw && fw.WordType == WordType.Regular && fw.Start < col && col < fw.End ? fw : null;

        int startC, endC;
        if (Inside(prevWord) is { } insidePrev)
            (startC, endC) = (insidePrev.Start, insidePrev.End);
        else if (Inside(nextWord) is { } insideNext)
            (startC, endC) = (insideNext.Start, insideNext.End);
        else
            (startC, endC) = (col, col);

        var selectionStart = cursor.SelectionStart;
        bool Contains(TextPosition p) => selectionStart.Start <= p && p <= selectionStart.End;
        int column;

        if (Contains(position))
        {
            column = selectionStart.End.Column;
        }
        else if (position <= selectionStart.Start)
        {
            column = Contains(new TextPosition(row, startC)) ? selectionStart.End.Column : startC;
        }
        else if (Contains(new TextPosition(row, endC)))
        {
            column = selectionStart.Start.Column;
        }
        else
        {
            column = endC;
        }

        return cursor.MoveTo(true, new TextPosition(row, column), 0);
    }

    /// <summary>The range a double click at <paramref name="p"/> selects, or null if empty.</summary>
    public static TextRange? WordAt(CursorConfig config, ICursorModel model, TextPosition p)
    {
        p = CursorModelHelpers.ValidatePosition(model, p);
        var state = WordSelection(config, model, SingleCursorState.FromPosition(p), false, p);
        var range = state.SelectionStart;

        return range.Start != range.End ? range : null;
    }

    /// <summary>Moves every cursor by words.</summary>
    public static void MoveWord(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        bool left,
        WordNavigationType nav,
        bool select
    )
    {
        var separators = nav == WordNavigationType.WordAccessibility
            ? Cursor.UsualWordSeparators
            : config.WordSeparators;
        var classifier = new WordClassifier(separators);
        var hasMulticursor = cursors.All.Count > 1;
        MoveSelectionsBy(model, cursors, select, position =>
            left
                ? MoveWordLeft(classifier, model, position, nav, hasMulticursor)
                : MoveWordRight(classifier, model, position, nav));
    }

    internal static void MoveSelectionsBy(
        ICursorModel model,
        CursorCollection cursors,
        bool select,
        Func<TextPosition, TextPosition> f
    )
    {
        var states = cursors.Selections.Select(sel =>
            {
                var to = f(sel.Head);
                var selection = select ? new Selection(sel.Anchor, to) : Selection.Collapsed(to);

                return SingleCursorState.FromSelection(selection);
            }
        ).ToList();
        cursors.ValidatedStates(model, states);
    }
}
