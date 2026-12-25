namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Typing, deleting, indenting and clipboard operations.</summary>
public static class Typing
{
    /// <summary>Types <paramref name="text"/> at every cursor, replacing selections.</summary>
    public static EditOperation TypeText(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        string text,
        EditOperationType? prev
    )
    {
        if (text is "\n" or "\r\n" or "\r")
            return LineBreak(config, model, cursors);
        var previous = prev ?? EditOperationType.Other;
        var selections = cursors.Selections;
        var commands = selections.Select(s => ReplaceCommand.Boxed(s.Range, text)).ToList();
        var kind = EditHelpers.TypingOperation(text, previous);

        return EditExecutor.ExecuteCommands(
            model,
            selections,
            commands,
            kind,
            EditHelpers.ShouldPushStackElementBetween(previous, kind),
            false
        );
    }

    /// <summary>An IME composition update (Monaco <c>TypeOperations.compositionType</c>).</summary>
    public static EditOperation CompositionType(
        ICursorModel model,
        CursorCollection cursors,
        string text,
        int replacePrevCharCnt,
        int replaceNextCharCnt,
        int positionDelta,
        EditOperationType? prev
    )
    {
        var previous = prev ?? EditOperationType.Other;
        var selections = cursors.Selections;

        if (text.Length == 0 && replacePrevCharCnt == 0 && replaceNextCharCnt == 0)
        {
            var moved = selections.Select(s =>
                {
                    var column = Math.Max(s.Head.Column + positionDelta, 0);

                    return Selection.Collapsed(new TextPosition(s.Head.Row, column));
                }
            ).ToList();

            return EditOperation.None(moved, previous);
        }

        var commands = selections.Select(s =>
            {
                if (!s.IsEmpty)
                    return null;
                var pos = s.Head;
                var start = Math.Max(pos.Column - replacePrevCharCnt, 0);
                var end = Math.Min(pos.Column + replaceNextCharCnt, model.LineMaxColumn(pos.Row));

                return (IEditCommand?)new ReplaceCommandWithOffsetCursorState(
                    new TextRange(new TextPosition(pos.Row, start), new TextPosition(pos.Row, end)),
                    text,
                    0,
                    positionDelta
                );
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(
            model,
            selections,
            commands,
            EditOperationType.TypingOther,
            EditHelpers.ShouldPushStackElementBetween(previous, EditOperationType.TypingOther),
            false
        );
    }

    private static string EnterText(CursorConfig config, ICursorModel model, TextRange range)
    {
        var line = model.LineContent(range.Start.Row);
        var indentation = Strings.Utf16Prefix(Strings.LeadingWhitespace(line), range.Start.Column);

        return "\n" + config.NormalizeIndentation(indentation);
    }

    /// <summary>Inserts a line break at every cursor, keeping the current line's indentation.</summary>
    public static EditOperation LineBreak(CursorConfig config, ICursorModel model, CursorCollection cursors)
    {
        var selections = cursors.Selections;
        var commands = selections.Select(s => ReplaceCommand.Boxed(s.Range, EnterText(config, model, s.Range))).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.TypingOther, true, false);
    }

    internal static IEditCommand? EnterCommand(
        CursorConfig config,
        ICursorModel model,
        bool keepPosition,
        TextRange range
    )
    {
        var text = EnterText(config, model, range);

        return keepPosition
            ? new ReplaceCommandWithoutChangingPosition(range, text)
            : ReplaceCommand.Boxed(range, text);
    }

    private static IEditCommand? ReplaceJumpToNextIndent(
        CursorConfig config,
        ICursorModel model,
        Selection selection
    )
    {
        string text;

        if (config.InsertSpaces)
        {
            var visibleColumn = config.VisibleColumnFromColumn(model, selection.Start);
            var spaces = config.IndentSize - visibleColumn % config.IndentSize;
            text = new string(' ', spaces);
        }
        else
        {
            text = "\t";
        }

        return ReplaceCommand.Boxed(selection.Range, text);
    }

    /// <summary>The Tab key without language rules.</summary>
    public static EditOperation Tab(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        TabWithGoodIndent(config, model, cursors, static _ => null);

    internal static EditOperation TabWithGoodIndent(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        Func<int, string?> goodIndent
    )
    {
        var selections = cursors.Selections;
        var commands = selections.Select(selection =>
            {
                var start = selection.Start;
                var end = selection.End;

                if (selection.IsEmpty)
                {
                    var line = model.LineContent(start.Row);

                    if (line.All(char.IsWhiteSpace))
                    {
                        var indent = goodIndent(start.Row) ?? "\t";
                        var possibleTypeText = config.NormalizeIndentation(indent);

                        if (!line.StartsWith(possibleTypeText, StringComparison.Ordinal))
                        {
                            var len = model.LineMaxColumn(start.Row);

                            return ReplaceCommand.Boxed(
                                new TextRange(new TextPosition(start.Row, 0), new TextPosition(start.Row, len)),
                                possibleTypeText
                            );
                        }
                    }

                    return ReplaceJumpToNextIndent(config, model, selection);
                }

                if (start.Row == end.Row)
                {
                    var maxColumn = model.LineMaxColumn(start.Row);

                    if (start.Column != 0 || end.Column != maxColumn)
                        return ReplaceJumpToNextIndent(config, model, selection);
                }

                return (IEditCommand?)new ShiftCommand(selection, config, false);
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
    }

    /// <summary>Shift+Tab: outdents the lines of every selection.</summary>
    public static EditOperation Outdent(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        Shift(config, model, cursors, true);

    internal static EditOperation Shift(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        bool unshift
    )
    {
        var selections = cursors.Selections;
        var commands = selections.Select(s => (IEditCommand?)new ShiftCommand(s, config, unshift)).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
    }

    /// <summary>Monaco <c>ShiftCommand.shiftIndent</c>/<c>unshiftIndent</c>.</summary>
    internal static string ShiftIndent(
        string line,
        int column,
        int tabSize,
        int indentSize,
        bool insertSpaces,
        bool unshift
    )
    {
        var contentStartVisibleColumn = Strings.VisibleColumnFromColumn(line, column, tabSize);

        if (insertSpaces)
        {
            var desired = unshift
                ? Strings.PrevIndentTabStop(contentStartVisibleColumn, indentSize)
                : Strings.NextIndentTabStop(contentStartVisibleColumn, indentSize);

            return new string(' ', desired / indentSize * indentSize);
        }
        else
        {
            var desired = unshift
                ? Strings.PrevRenderTabStop(contentStartVisibleColumn, tabSize)
                : Strings.NextRenderTabStop(contentStartVisibleColumn, tabSize);

            return new string('\t', desired / tabSize);
        }
    }

    internal sealed class ShiftCommand : IEditCommand
    {
        private readonly Selection _selection;
        private readonly bool _unshift;
        private readonly int _tabSize;
        private readonly int _indentSize;
        private readonly bool _insertSpaces;
        private readonly bool _useTabStops;
        private TrackedId? _tracked;
        private bool _useLastEditRangeForCursorEndPosition;
        private bool _selectionStartColumnStaysPut;

        public ShiftCommand(Selection selection, CursorConfig config, bool unshift)
        {
            _selection = selection;
            _unshift = unshift;
            _tabSize = config.TabSize;
            _indentSize = config.IndentSize;
            _insertSpaces = config.InsertSpaces;
            _useTabStops = config.UseTabStops;
        }

        public void EditOperations(ICursorModel model, EditBuilder builder)
        {
            var startLine = _selection.Start.Row;
            var endLine = _selection.End.Row;
            if (_selection.End.Column == 0 && startLine != endLine)
                endLine--;
            var shouldIndentEmptyLines = startLine == endLine;

            if (_useTabStops)
            {
                if (_selection.IsEmpty && model.LineContent(startLine).All(char.IsWhiteSpace))
                    _useLastEditRangeForCursorEndPosition = true;

                for (var row = startLine; row <= endLine; row++)
                {
                    var line = model.LineContent(row);
                    var firstNonWs = Strings.FirstNonWhitespaceIndex(line);

                    if (_unshift && (line.Length == 0 || firstNonWs == 0))
                        continue;
                    if (!shouldIndentEmptyLines && !_unshift && line.Length == 0)
                        continue;
                    var indentationEndIndex = firstNonWs ?? line.Length;

                    if (_unshift && indentationEndIndex == 0)
                        continue;
                    var desired = ShiftIndent(
                        line,
                        indentationEndIndex,
                        _tabSize,
                        _indentSize,
                        _insertSpaces,
                        _unshift
                    );
                    builder.AddEdit(
                        new TextRange(new TextPosition(row, 0), new TextPosition(row, indentationEndIndex)),
                        desired
                    );
                    if (row == startLine && !_selection.IsEmpty)
                        _selectionStartColumnStaysPut = _selection.Start.Column <= indentationEndIndex;
                }
            }
            else
            {
                if (!_unshift && _selection.IsEmpty && model.LineMaxColumn(startLine) == 0)
                    _useLastEditRangeForCursorEndPosition = true;
                var oneIndent = _insertSpaces ? new string(' ', _indentSize) : "\t";

                for (var row = startLine; row <= endLine; row++)
                {
                    var line = model.LineContent(row);
                    var firstNonWs = Strings.FirstNonWhitespaceIndex(line);

                    if (_unshift && (line.Length == 0 || firstNonWs == 0))
                        continue;
                    if (!shouldIndentEmptyLines && !_unshift && line.Length == 0)
                        continue;
                    var indentationEndIndex = firstNonWs ?? line.Length;

                    if (_unshift && indentationEndIndex == 0)
                        continue;

                    if (_unshift)
                    {
                        indentationEndIndex = Math.Min(indentationEndIndex, _indentSize);
                        var tabIndex = line.IndexOf('\t', 0, indentationEndIndex);
                        if (tabIndex >= 0)
                            indentationEndIndex = tabIndex + 1;
                        builder.AddEdit(
                            new TextRange(new TextPosition(row, 0), new TextPosition(row, indentationEndIndex)),
                            ""
                        );
                    }
                    else
                    {
                        builder.AddEdit(
                            new TextRange(new TextPosition(row, 0), new TextPosition(row, 0)),
                            oneIndent
                        );
                        if (row == startLine && !_selection.IsEmpty)
                            _selectionStartColumnStaysPut = _selection.Start.Column == 0;
                    }
                }
            }

            _tracked = builder.TrackSelection(_selection, null);
        }

        public Selection ComputeCursorState(CursorStateHelper helper)
        {
            if (_useLastEditRangeForCursorEndPosition)
                return Selection.Collapsed(helper.InverseEditRanges[0].End);
            var result = helper.TrackedSelection(_tracked!.Value);

            if (_selectionStartColumnStaysPut)
            {
                var initialStartColumn = _selection.Start.Column;

                if (result.Start.Column <= initialStartColumn)
                    return result;
                var start = new TextPosition(result.Start.Row, initialStartColumn);

                return result.IsReversed
                    ? new Selection(result.End, start)
                    : new Selection(start, result.End);
            }

            return result;
        }
    }

    // Deleting

    private static TextRange DeleteLeftRange(CursorConfig config, ICursorModel model, Selection selection)
    {
        if (!selection.IsEmpty)
            return selection.Range;
        var position = selection.Head;

        if (config.UseTabStops && position.Column > 0)
        {
            var line = model.LineContent(position.Row);
            var lastIndentationColumn = Strings.FirstNonWhitespaceIndex(line) ?? line.Length;

            if (position.Column <= lastIndentationColumn)
            {
                var fromVisibleColumn = config.VisibleColumnFromColumn(model, position);
                var toVisibleColumn = Strings.PrevIndentTabStop(fromVisibleColumn, config.IndentSize);
                var toColumn = config.ColumnFromVisibleColumn(model, position.Row, toVisibleColumn);

                return new TextRange(new TextPosition(position.Row, toColumn), position);
            }
        }

        return new TextRange(PositionAfterDeleteLeft(model, position), position);
    }

    private static TextPosition PositionAfterDeleteLeft(ICursorModel model, TextPosition position)
    {
        if (position.Column > 0)
        {
            var line = model.LineContent(position.Row);

            return new TextPosition(position.Row, Strings.LeftDeleteOffset(position.Column, line));
        }

        if (position.Row > 0)
            return new TextPosition(position.Row - 1, model.LineMaxColumn(position.Row - 1));

        return position;
    }

    /// <summary>Backspace without auto-closing pair deletion.</summary>
    public static EditOperation DeleteLeft(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        EditOperationType? prev
    )
    {
        var selections = cursors.Selections;
        var pushBefore = prev != EditOperationType.DeletingLeft;
        var commands = selections.Select(s =>
            {
                var range = DeleteLeftRange(config, model, s);

                if (range.Start == range.End)
                    return null;
                if (range.Start.Row != range.End.Row)
                    pushBefore = true;

                return ReplaceCommand.Boxed(range, "");
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.DeletingLeft, pushBefore, false);
    }

    private static TextRange DeleteRightRange(CursorConfig config, ICursorModel model, Selection selection)
    {
        if (!selection.IsEmpty)
            return selection.Range;
        var position = selection.Head;
        var rightOfPosition = Movement.Right(config, model, position);

        if (config.TrimWhitespaceOnDelete && rightOfPosition.Row != position.Row)
        {
            var currentLineHasContent = CursorModelHelpers.FirstNonWhitespaceColumn(model, position.Row) is not null;

            if (currentLineHasContent
                && CursorModelHelpers.FirstNonWhitespaceColumn(model, rightOfPosition.Row) is { } firstNonWs)
                return new TextRange(position, new TextPosition(rightOfPosition.Row, firstNonWs));
        }

        return new TextRange(
            position<rightOfPosition ? position : rightOfPosition,
            position> rightOfPosition ? position : rightOfPosition
        );
    }

    /// <summary>Delete without language rules.</summary>
    public static EditOperation DeleteRight(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        EditOperationType? prev
    )
    {
        var selections = cursors.Selections;
        var pushBefore = prev != EditOperationType.DeletingRight;
        var commands = selections.Select(s =>
            {
                var range = DeleteRightRange(config, model, s);

                if (range.Start == range.End)
                    return null;
                if (range.Start.Row != range.End.Row)
                    pushBefore = true;

                return ReplaceCommand.Boxed(range, "");
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.DeletingRight, pushBefore, false);
    }

    private static EditOperation DeleteRanges(
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        IReadOnlyList<TextRange> ranges
    )
    {
        var commands = ranges.Select(r => ReplaceCommand.Boxed(r, "")).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
    }

    /// <summary>Deletes words to the left or right of every cursor.</summary>
    public static EditOperation DeleteWord(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        bool left,
        WordNavigationType nav,
        bool whitespaceHeuristics
    )
    {
        var classifier = new WordClassifier(config.WordSeparators);
        var selections = cursors.Selections;
        var ranges = selections.Select(selection =>
            {
                var ctx = new DeleteWordContext(classifier, model, selection, whitespaceHeuristics);

                if (left)
                    return Word.DeleteWordLeftRange(ctx, nav) ?? new TextRange(TextPosition.Zero, TextPosition.Zero);

                return Word.DeleteWordRightRange(ctx, nav)
                       ?? new TextRange(
                           CursorModelHelpers.MaxPosition(model),
                           CursorModelHelpers.MaxPosition(model)
                       );
            }
        ).ToList();

        return DeleteRanges(model, selections, ranges);
    }

    public static EditOperation DeleteWordLeft(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        DeleteWord(config, model, cursors, true, WordNavigationType.WordStart, true);

    public static EditOperation DeleteWordRight(CursorConfig config, ICursorModel model, CursorCollection cursors) =>
        DeleteWord(config, model, cursors, false, WordNavigationType.WordEnd, true);

    public static EditOperation DeleteWordPart(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        bool left
    )
    {
        var classifier = new WordClassifier(config.WordSeparators);
        var selections = cursors.Selections;
        var ranges = selections.Select(selection =>
            {
                var ctx = new DeleteWordContext(classifier, model, selection, true);

                if (left)
                    return Word.DeleteWordPartLeftRange(ctx) ?? new TextRange(TextPosition.Zero, TextPosition.Zero);

                return Word.DeleteWordPartRightRange(ctx)
                       ?? new TextRange(
                           CursorModelHelpers.MaxPosition(model),
                           CursorModelHelpers.MaxPosition(model)
                       );
            }
        ).ToList();

        return DeleteRanges(model, selections, ranges);
    }

    public static EditOperation DeleteInsideWord(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        bool onlyWord
    )
    {
        var classifier = new WordClassifier(config.WordSeparators);
        var selections = cursors.Selections;
        var ranges = selections.Select(s => Word.DeleteInsideWordRange(classifier, model, s, onlyWord)).ToList();

        return DeleteRanges(model, selections, ranges);
    }

    /// <summary>Monaco <c>deleteAllLeft</c>: deletes from each cursor to the start of its line.</summary>
    public static EditOperation DeleteAllLeft(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors
    )
    {
        var primaryCursor = cursors.Primary.Selection.Range;
        var sortedSelections = cursors.Selections.OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
        var ranges = sortedSelections.Select(s =>
            {
                var start = s.Start;

                if (s.IsEmpty)
                {
                    if (start.Column == 0)
                    {
                        var fromRow = Math.Max(start.Row - 1, 0);
                        var fromColumn = start.Row == 0 ? 0 : model.LineMaxColumn(fromRow);

                        return new TextRange(new TextPosition(fromRow, fromColumn), new TextPosition(start.Row, 0));
                    }

                    return new TextRange(new TextPosition(start.Row, 0), start);
                }

                return new TextRange(new TextPosition(start.Row, 0), s.End);
            }
        ).ToList();

        static bool Intersects(TextRange a, TextRange b)
        {
            var aStart = a.Start > b.Start ? a.Start : b.Start;
            var aEnd = a.End < b.End ? a.End : b.End;

            return aStart <= aEnd;
        }

        var effective = new List<TextRange>();

        for (var i = 0; i < ranges.Count; i++)
        {
            if (i + 1 < ranges.Count)
            {
                if (Intersects(ranges[i], ranges[i + 1]))
                {
                    var start = ranges[i].Start < ranges[i + 1].Start ? ranges[i].Start : ranges[i + 1].Start;
                    var end = ranges[i].End > ranges[i + 1].End ? ranges[i].End : ranges[i + 1].End;
                    ranges[i + 1] = new TextRange(start, end);
                }
                else
                {
                    effective.Add(ranges[i]);
                }
            }
            else
            {
                effective.Add(ranges[i]);
            }
        }

        Selection? endPrimary = null;
        var endCursorState = new List<Selection>();
        var deletedLines = 0;

        foreach (var range in effective)
        {
            var endCursor = range.End.Column == 0 && deletedLines > 0
                ? Selection.Collapsed(new TextPosition(range.Start.Row - deletedLines, range.Start.Column))
                : Selection.Collapsed(range.Start);
            deletedLines += range.End.Row - range.Start.Row;
            if (Intersects(range, primaryCursor))
                endPrimary = endCursor;
            else
                endCursorState.Add(endCursor);
        }

        if (endPrimary is { } primary)
            endCursorState.Insert(0, primary);

        return new EditOperation
        {
            Edits = effective.Where(r => r.Start != r.End).Select(r => (r, "")).ToList(),
            SelectionsAfter = endCursorState,
            Kind = EditOperationType.Other,
            PushStackElementBefore = true,
            PushStackElementAfter = true,
        };
    }

    // Clipboard

    /// <summary>Cut: deletes the selections; empty selections cut their whole line when enabled.</summary>
    public static EditOperation Cut(CursorConfig config, ICursorModel model, CursorCollection cursors)
    {
        var selections = cursors.Selections.OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
        var lineCount = model.LineCount;
        TextRange? lastCutRange = null;
        var commands = selections.Select(selection =>
            {
                if (!selection.IsEmpty)
                    return ReplaceCommand.Boxed(selection.Range, "");
                if (!config.EmptySelectionClipboard)
                    return null;
                var position = selection.Head;
                var row = position.Row;
                TextRange range;

                if (row + 1 < lineCount)
                {
                    range = new TextRange(new TextPosition(row, 0), new TextPosition(row + 1, 0));
                }
                else if (row > 0 && (lastCutRange is null || lastCutRange.Value.End.Row != row))
                {
                    range = new TextRange(
                        new TextPosition(row - 1, model.LineMaxColumn(row - 1)),
                        new TextPosition(row, model.LineMaxColumn(row))
                    );
                }
                else
                {
                    range = new TextRange(
                        new TextPosition(row, 0),
                        new TextPosition(row, model.LineMaxColumn(row))
                    );
                }

                lastCutRange = range;

                return range.Start == range.End ? null : ReplaceCommand.Boxed(range, "");
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
    }

    /// <summary>The text to put on the clipboard for copy/cut.</summary>
    public static (string Text, bool FromEmptySelection, List<string> MultiCursorText) CopyText(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors
    )
    {
        var selections = cursors.Selections;
        var isFromEmptySelection =
            config.EmptySelectionClipboard && selections.Count == 1 && selections[0].IsEmpty;
        var ranges = selections.Select(s => s.Range).OrderBy(r => r.Start).ThenBy(r => r.End).ToList();
        var hasEmptyRange = ranges.Any(r => r.Start == r.End);
        var hasNonEmptyRange = ranges.Any(r => r.Start != r.End);

        if (!hasNonEmptyRange && !config.EmptySelectionClipboard)
            return ("", isFromEmptySelection, []);
        var result = new List<string>();

        if (hasEmptyRange && config.EmptySelectionClipboard)
        {
            int? prevRow = null;

            foreach (var range in ranges)
            {
                var row = range.Start.Row;

                if (range.Start == range.End)
                {
                    if (prevRow != row)
                        result.Add(model.LineContent(row) + "\n");
                }
                else
                {
                    result.Add(CursorModelHelpers.ValueInRange(model, range));
                }

                prevRow = row;
            }
        }
        else
        {
            foreach (var range in ranges)
            {
                if (range.Start != range.End)
                    result.Add(CursorModelHelpers.ValueInRange(model, range));
            }
        }

        if (result.Count == 1)
            return (result[0], isFromEmptySelection, []);

        return (string.Join("\n", result), isFromEmptySelection, result);
    }

    private static List<string>? DistributePasteToCursors(
        CursorConfig config,
        IReadOnlyList<Selection> selections,
        string text,
        bool pasteOnNewLine,
        IReadOnlyList<string> multicursorText
    )
    {
        if (selections.Count == 1)
            return null;
        if (multicursorText.Count == selections.Count)
            return multicursorText.ToList();
        if (pasteOnNewLine)
            return null;

        if (config.MultiCursorPaste == MultiCursorPaste.Spread)
        {
            if (text.EndsWith('\n'))
                text = text[..^1];
            if (text.EndsWith('\r'))
                text = text[..^1];
            var lines = text.Split("\r\n", StringSplitOptions.None)
                .SelectMany(l => l.Split(['\r', '\n'], StringSplitOptions.None))
                .ToList();

            if (lines.Count == selections.Count)
                return lines;
        }

        return null;
    }

    /// <summary>Paste (Monaco <c>PasteOperation.getEdits</c>).</summary>
    public static EditOperation Paste(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        string text,
        bool pastedFromEmptySelection,
        IReadOnlyList<string>? multicursorText
    )
    {
        var pasteOnNewLine = config.EmptySelectionClipboard && pastedFromEmptySelection;
        var selections = cursors.Selections.ToList();
        text = LineEndings.Normalize(text);
        var distributed = DistributePasteToCursors(config, selections, text, pasteOnNewLine, multicursorText ?? []);

        if (distributed is not null)
        {
            selections = selections.OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
            var commands = selections.Zip(distributed, (s, t) => ReplaceCommand.Boxed(s.Range, t)).ToList();

            return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
        }

        var pasteCommands = selections.Select(selection =>
            {
                var position = selection.Head;
                if (pasteOnNewLine && !selection.IsEmpty)
                    pasteOnNewLine = false;
                var lastCharIsNewline = text.Length > 0 && text[^1] == '\n';
                var onlyTrailingNewline = lastCharIsNewline && text.IndexOf('\n') == text.Length - 1;
                if (pasteOnNewLine && !onlyTrailingNewline)
                    pasteOnNewLine = false;

                if (pasteOnNewLine)
                {
                    var at = new TextPosition(position.Row, 0);

                    return (IEditCommand?)new ReplaceCommandThatPreservesSelection(
                        new TextRange(at, at),
                        text,
                        selection,
                        true
                    );
                }

                return ReplaceCommand.Boxed(selection.Range, text);
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(model, selections, pasteCommands, EditOperationType.Other, true, true);
    }
}
