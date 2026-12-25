namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Language-aware typing: auto-closing pairs, overtyping, surround, electric characters, onEnter and indentation.</summary>
public static class LanguageTyping
{
    /// <summary>Types <paramref name="text"/> at every cursor, giving the language a chance to intercept it.</summary>
    public static EditOperation TypeWithLanguage(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        string text,
        EditOperationType? prev,
        LanguageContext? lang
    )
    {
        if (lang is null)
            return Typing.TypeText(config, model, cursors, text, prev);
        if (text is "\n" or "\r\n" or "\r")
            return LineBreakWithLanguage(config, model, cursors, lang);
        if (Strings.Graphemes(text).Count() != 1)
            return Typing.TypeText(config, model, cursors, text, prev);
        var support = new LanguageSupport(lang);
        var selections = cursors.Selections;
        var prevKind = prev ?? EditOperationType.Other;
        var autoClosed = cursors.AutoClosedRanges.ClosingRanges();

        if (AutoIndentType(config, support, model, selections, text) is { } indentOp)
            return indentOp;
        if (IsAutoClosingOvertype(config, support, model, selections, autoClosed, text))
            return AutoClosingOvertype(model, selections, text, prevKind);
        if (GetAutoClosingPair(config, support, model, selections, text) is { } pair)
            return AutoClosingOpenCharType(model, selections, text, pair);
        if (IsSurroundSelectionType(config, support, model, selections, text))
            return SurroundSelectionType(support, model, selections, text);
        if (ElectricChar(config, support, model, selections, text, prevKind) is { } electric)
            return electric;

        return Typing.TypeText(config, model, cursors, text, prev);
    }

    /// <summary>Inserts a line break at every cursor and indents the new line according to the language.</summary>
    public static EditOperation LineBreakWithLanguage(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        LanguageContext? lang
    )
    {
        if (lang is null)
            return Typing.LineBreak(config, model, cursors);
        var support = new LanguageSupport(lang);
        var selections = cursors.Selections;
        var commands = selections.Select(s => EnterCommandWithLanguage(config, support, model, false, s.Range)).ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.TypingOther, true, false);
    }

    /// <summary>Backspace: between an auto-closing pair deletes both, else like <see cref="Typing.DeleteLeft"/>.</summary>
    public static EditOperation DeleteLeftWithLanguage(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        EditOperationType? prev,
        LanguageContext? lang
    )
    {
        if (lang is null)
            return Typing.DeleteLeft(config, model, cursors, prev);
        var support = new LanguageSupport(lang);
        var selections = cursors.Selections;
        var autoClosed = cursors.AutoClosedRanges.ClosingRanges();

        if (IsAutoClosingPairDelete(config, support, model, selections, autoClosed))
        {
            var commands = selections.Select(s =>
                {
                    var p = s.Head;

                    return ReplaceCommand.Boxed(
                        new TextRange(new TextPosition(p.Row, p.Column - 1), new TextPosition(p.Row, p.Column + 1)),
                        ""
                    );
                }
            ).ToList();

            return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.DeletingLeft, true, false);
        }

        return Typing.DeleteLeft(config, model, cursors, prev);
    }

    /// <summary>Tab: on a whitespace-only line indents to the language's expected indentation.</summary>
    public static EditOperation TabWithLanguage(
        CursorConfig config,
        ICursorModel model,
        CursorCollection cursors,
        LanguageContext? lang
    )
    {
        if (lang is null)
            return Typing.Tab(config, model, cursors);
        var support = new LanguageSupport(lang);

        return Typing.TabWithGoodIndent(
            config,
            model,
            cursors,
            row => LanguageIndentation.GoodIndentForLine(config, support, model, row)
        );
    }

    // Enter

    private static IEditCommand? TypeCommand(TextRange range, string text, bool keepPosition) =>
        keepPosition
            ? new ReplaceCommandWithoutChangingPosition(range, text)
            : ReplaceCommand.Boxed(range, text);

    internal static IEditCommand? EnterCommandWithLanguage(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        bool keepPosition,
        TextRange range
    )
    {
        if (config.AutoIndent == AutoIndent.None)
            return TypeCommand(range, "\n", keepPosition);
        var line = model.LineContent(range.Start.Row);
        var indentation = Strings.Utf16Prefix(Strings.LeadingWhitespace(line), range.Start.Column);

        if (config.AutoIndent == AutoIndent.Keep)
            return TypeCommand(range, "\n" + config.NormalizeIndentation(indentation), keepPosition);

        if (LanguageIndentation.EnterAction(config.AutoIndent, lang, model, range) is { } enter)
        {
            switch (enter.IndentAction)
            {
                case IndentAction.None:
                case IndentAction.Indent:

                    return TypeCommand(
                        range,
                        "\n" + config.NormalizeIndentation(enter.Indentation + enter.AppendText),
                        keepPosition
                    );
                case IndentAction.IndentOutdent:
                {
                    var normalIndent = config.NormalizeIndentation(enter.Indentation);
                    var increasedIndent = config.NormalizeIndentation(enter.Indentation + enter.AppendText);
                    var text = $"\n{increasedIndent}\n{normalIndent}";

                    if (keepPosition)
                        return new ReplaceCommandWithoutChangingPosition(range, text);

                    return new ReplaceCommandWithOffsetCursorState(
                        range,
                        text,
                        -1,
                        increasedIndent.Length - normalIndent.Length
                    );
                }
                case IndentAction.Outdent:
                {
                    var actualIndentation = LanguageIndentation.UnshiftIndent(config, enter.Indentation);
                    var text = "\n" + config.NormalizeIndentation(actualIndentation + enter.AppendText);

                    return TypeCommand(range, text, keepPosition);
                }
            }
        }

        if (config.AutoIndent >= AutoIndent.Full
            && LanguageIndentation.IndentForEnter(config, lang, model, range) is { } enterIndent)
        {
            var afterEnter = enterIndent.After;
            var oldEndViewColumn = (long)config.VisibleColumnFromColumn(model, range.End);
            var oldEndColumn = range.End.Column;
            var newLine = CursorModelHelpers.LineUnits(model, range.End.Row);
            var firstNonWhitespace = Strings.FirstNonWhitespaceIndex(newLine);
            var end = firstNonWhitespace is { } f
                ? new TextPosition(range.End.Row, Math.Max(range.End.Column, f))
                : new TextPosition(range.End.Row, model.LineMaxColumn(range.End.Row));
            var effectiveRange = new TextRange(range.Start, end);
            afterEnter = config.NormalizeIndentation(afterEnter);
            var text = "\n" + afterEnter;

            if (keepPosition)
                return new ReplaceCommandWithoutChangingPosition(effectiveRange, text);
            var offset = 0L;

            if (firstNonWhitespace is { } fn && oldEndColumn <= fn)
            {
                if (!config.InsertSpaces)
                    oldEndViewColumn = (long)Math.Ceiling(oldEndViewColumn / (double)config.IndentSize);
                offset = Math.Min(oldEndViewColumn + 1 - afterEnter.Length - 1, 0);
            }

            return new ReplaceCommandWithOffsetCursorState(effectiveRange, text, 0, (int)offset);
        }

        var fallback = "\n" + config.NormalizeIndentation(indentation);

        return TypeCommand(range, fallback, keepPosition);
    }

    // Auto-indent on type

    private static EditOperation? AutoIndentType(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch
    )
    {
        if (config.AutoIndent < AutoIndent.Full)
            return null;
        var indentationForSelections = new List<(Selection Selection, string Indentation)>(selections.Count);

        foreach (var selection in selections)
        {
            var actual = LanguageIndentation.IndentActionForType(config, lang, model, selection.Range, ch);

            if (actual is null)
                return null;
            var current = LanguageIndentation.IndentationAtPosition(model, selection.Start);

            if (actual == config.NormalizeIndentation(current))
                return null;
            indentationForSelections.Add((selection, actual));
        }

        var pair = GetAutoClosingPair(config, lang, model, selections, ch);
        var autoCloseWithUndoStop = pair is not null && pair.Open.Length > ch.Length;
        var commands = indentationForSelections.Select(item =>
            {
                var (selection, indentation) = item;

                if (pair is { } p && !autoCloseWithUndoStop)
                {
                    var (range, text) = EditFromIndentation(config, model, indentation, selection, ch, false);

                    return (IEditCommand?)new TypeWithIndentationAndAutoClosingCommand(
                        range,
                        text,
                        selection.Range,
                        ch,
                        p.Close
                    );
                }
                else
                {
                    var (range, text) = EditFromIndentation(config, model, indentation, selection, ch, true);

                    return ReplaceCommand.Boxed(range, text);
                }
            }
        ).ToList();

        if (pair is { } autoPair && autoCloseWithUndoStop)
            return TypeAndAutoCloseWithUndoStop(model, selections, commands, ch, autoPair.Close);

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.TypingOther, true, false);
    }

    private static (TextRange Range, string Text) EditFromIndentation(
        CursorConfig config,
        ICursorModel model,
        string indentation,
        Selection selection,
        string ch,
        bool includeCh
    )
    {
        var start = selection.Start;
        var text = config.NormalizeIndentation(indentation);
        var line = model.LineContent(start.Row);

        if (Strings.FirstNonWhitespaceIndex(line) is { } first)
        {
            var a = first;
            var b = start.Column;
            text += Strings.Utf16Slice(line, Math.Min(a, b), Math.Max(a, b));
        }

        if (includeCh)
            text += ch;

        return (new TextRange(new TextPosition(start.Row, 0), selection.End), text);
    }

    // Auto-closing

    private static bool IsAutoClosingOvertype(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        IReadOnlyList<TextRange> autoClosed,
        string ch
    )
    {
        if (config.AutoClosingOvertype == AutoClosingEditStrategy.Never || !lang.HasSingleCharClose(ch))
            return false;

        foreach (var selection in selections)
        {
            if (!selection.IsEmpty)
                return false;
            var position = selection.Head;
            var line = CursorModelHelpers.LineUnits(model, position.Row);
            var c = position.Column;

            if (c >= line.Length || line[c] != ch[0])
                return false;
            if (LanguageSupport.IsQuote(ch) && c >= 2 && line[c - 1] == '\\')
                return false;
            if (config.AutoClosingOvertype == AutoClosingEditStrategy.Auto
                && !autoClosed.Any(r => r.Start == position))
                return false;
        }

        return true;
    }

    private static EditOperation AutoClosingOvertype(
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch,
        EditOperationType prev
    )
    {
        var commands = selections.Select(s =>
            {
                var p = s.Head;

                return ReplaceCommand.Boxed(new TextRange(p, new TextPosition(p.Row, p.Column + 1)), ch);
            }
        ).ToList();

        return EditExecutor.ExecuteCommands(
            model,
            selections,
            commands,
            EditOperationType.TypingOther,
            EditHelpers.ShouldPushStackElementBetween(prev, EditOperationType.TypingOther),
            false
        );
    }

    private sealed record PairToClose(string Open, string Close);

    private static PairToClose? GetAutoClosingPair(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch
    )
    {
        if (selections.Any(s => !s.IsEmpty))
            return null;
        var positions = selections.Select(s => s.Head).ToList();
        var pair = FindAutoClosingPairOpen(lang, model, positions, ch);

        if (pair is null)
            return null;

        AutoClosingStrategy strategy;
        bool forQuotes;
        bool checkBracketBalance;

        if (LanguageSupport.IsQuote(ch))
        {
            strategy = config.AutoClosingQuotes;
            forQuotes = true;
            checkBracketBalance = false;
        }
        else if (lang.BlockCommentStart is { Length: > 0 } start && pair.Open.Contains(start))
        {
            strategy = config.AutoClosingComments;
            forQuotes = false;
            checkBracketBalance = false;
        }
        else
        {
            strategy = config.AutoClosingBrackets;
            forQuotes = false;
            checkBracketBalance = true;
        }

        if (strategy == AutoClosingStrategy.Never)
            return null;

        var containedPair = FindContainedAutoClosingPair(lang, pair);
        var containedClose = containedPair?.Close ?? "";
        var isContainedPairPresent = true;
        var brackets = Brackets.Configured(lang.Config);
        var classifier = new WordClassifier(config.WordSeparators);

        foreach (var position in positions)
        {
            var line = CursorModelHelpers.LineUnits(model, position.Row);
            var c = Math.Min(position.Column, line.Length);
            var lineBefore = line[..c];
            var lineAfter = line[c..];
            if (!lineAfter.StartsWith(containedClose, StringComparison.Ordinal))
                isContainedPairPresent = false;

            if (lineAfter.Length > 0)
            {
                var characterAfter = lineAfter[0];

                if (!IsBeforeClosingBrace(lang, lineAfter)
                    && !lang.ShouldAutoCloseBefore(strategy, forQuotes, characterAfter))
                    return null;
            }

            if (checkBracketBalance
                && strategy != AutoClosingStrategy.Always
                && brackets is not null
                && Brackets.HasUnmatchedClosingBracketAfter(model, brackets, position, pair.Open, lang.IsSkippable))
                return null;
            if (pair.OpenLen == 1
                && (ch == "'" || ch == "\"")
                && strategy != AutoClosingStrategy.Always
                && lineBefore.Length > 0
                && classifier.Get(lineBefore[^1]) == WordCharClass.Regular)
                return null;
            if (!pair.IsOk(lang.TokenBefore(model, position.Row, position.Column)))
                return null;
            if (pair.FindNeutralCharacter() is { } neutral
                && !pair.IsOk(lang.TokenTypeIfInserting(model, position.Row, position.Column, neutral)))
                return null;
        }

        var close = isContainedPairPresent
            ? pair.Close[..(pair.Close.Length - containedClose.Length)]
            : pair.Close;

        return new PairToClose(pair.Open, close);
    }

    private static ResolvedAutoClosingPair? FindAutoClosingPairOpen(
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<TextPosition> positions,
        string ch
    )
    {
        ResolvedAutoClosingPair? result = null;

        foreach (var candidate in lang.PairsOpenByEnd(ch))
        {
            if (result is not null && candidate.OpenLen <= result.OpenLen)
                continue;
            var isMatch = positions.All(p =>
                {
                    var line = model.LineContent(p.Row);
                    var start = Math.Max(p.Column - (candidate.OpenLen - 1), 0);
                    var relevant = Strings.Utf16Slice(line, start, p.Column);

                    return relevant + ch == candidate.Open;
                }
            );
            if (isMatch)
                result = candidate;
        }

        return result;
    }

    private static ResolvedAutoClosingPair? FindContainedAutoClosingPair(
        LanguageSupport lang,
        ResolvedAutoClosingPair pair
    )
    {
        if (pair.OpenLen <= 1)
            return null;
        if (pair.Close.Length == 0)
            return null;
        var last = pair.Close[^1];
        ResolvedAutoClosingPair? result = null;

        foreach (var candidate in lang.PairsCloseByEnd(last))
        {
            if (candidate.Open != pair.Open
                && pair.Open.Contains(candidate.Open)
                && pair.Close.EndsWith(candidate.Close, StringComparison.Ordinal)
                && (result is null || candidate.OpenLen > result.OpenLen))
                result = candidate;
        }

        return result;
    }

    private static bool IsBeforeClosingBrace(LanguageSupport lang, string lineAfter)
    {
        if (lineAfter.Length == 0)
            return false;
        var next = lineAfter[0];
        var beforeStarting = lang.PairsOpenByStart(next).Any(p => lineAfter.StartsWith(p.Open, StringComparison.Ordinal));
        var beforeClosing = lang.PairsCloseByStart(next).Any(p => lineAfter.StartsWith(p.Close, StringComparison.Ordinal));

        return !beforeStarting && beforeClosing;
    }

    private static EditOperation AutoClosingOpenCharType(
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch,
        PairToClose pair
    )
    {
        if (pair.Open.Length > ch.Length)
        {
            var commands = selections.Select(s => ReplaceCommand.Boxed(s.Range, ch)).ToList();

            return TypeAndAutoCloseWithUndoStop(model, selections, commands, ch, pair.Close);
        }

        var pairCommands = selections
            .Select(s => (IEditCommand?)new TypeWithAutoClosingCommand(s.Range, ch, true, pair.Close))
            .ToList();

        return EditExecutor.ExecuteCommands(model, selections, pairCommands, EditOperationType.TypingOther, true, false);
    }

    private static EditOperation TypeAndAutoCloseWithUndoStop(
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        IReadOnlyList<IEditCommand?> typeCommands,
        string ch,
        string close
    )
    {
        var commandCount = typeCommands.Count;
        var result = EditExecutor.ExecuteCommands(model, selections, typeCommands, EditOperationType.TypingOther, true, true);
        var chLen = ch.Length;
        var after = result.SelectionsAfter;
        var canAutoClose = result.Edits.Count > 0
                           && after.Count == commandCount
                           && after.All(s => s.IsEmpty && s.Head.Column >= chLen);

        if (canAutoClose)
        {
            var commands = after
                .Select(s => (IEditCommand?)new TypeWithAutoClosingCommand(s.Range, ch, false, close))
                .ToList();
            result.FollowUp = EditExecutor.ExecuteCommands(
                model,
                after,
                commands,
                EditOperationType.TypingOther,
                false,
                false
            );
        }

        return result;
    }

    private static bool IsAutoClosingPairDelete(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        IReadOnlyList<TextRange> autoClosed
    )
    {
        if (config.AutoClosingBrackets == AutoClosingStrategy.Never
            && config.AutoClosingQuotes == AutoClosingStrategy.Never)
            return false;
        if (config.AutoClosingDelete == AutoClosingEditStrategy.Never)
            return false;

        foreach (var selection in selections)
        {
            if (!selection.IsEmpty)
                return false;
            var position = selection.Head;
            var line = CursorModelHelpers.LineUnits(model, position.Row);
            var c = position.Column;

            if (c < 1 || c >= line.Length)
                return false;
            var character = line[c - 1].ToString();
            var afterCharacter = line[c].ToString();
            var candidates = lang.PairsOpenByEnd(character).ToList();

            if (candidates.Count == 0)
                return false;
            var strategy = LanguageSupport.IsQuote(character)
                ? config.AutoClosingQuotes
                : config.AutoClosingBrackets;

            if (strategy == AutoClosingStrategy.Never)
                return false;
            if (!candidates.Any(p => p.Open == character && p.Close == afterCharacter))
                return false;
            if (config.AutoClosingDelete == AutoClosingEditStrategy.Auto
                && !autoClosed.Any(r => r.Start == position))
                return false;
        }

        return true;
    }

    // Surround selection

    private static bool ShouldSurroundChar(CursorConfig config, string ch) =>
        LanguageSupport.IsQuote(ch)
            ? config.AutoSurround is AutoSurroundStrategy.Quotes or AutoSurroundStrategy.LanguageDefined
            : config.AutoSurround is AutoSurroundStrategy.Brackets or AutoSurroundStrategy.LanguageDefined;

    private static bool IsSurroundSelectionType(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch
    )
    {
        if (!ShouldSurroundChar(config, ch) || lang.SurroundingClose(ch) is null)
            return false;
        var isTypingAQuote = LanguageSupport.IsQuote(ch);

        foreach (var selection in selections)
        {
            if (selection.IsEmpty)
                return false;
            var (start, end) = (selection.Start, selection.End);
            var onlyWhitespace = true;

            for (var row = start.Row; row <= end.Row && onlyWhitespace; row++)
            {
                var line = model.LineContent(row);
                var from = row == start.Row ? start.Column : 0;
                var to = row == end.Row ? end.Column : int.MaxValue;
                onlyWhitespace = Strings.Utf16Slice(line, from, to).All(c => c == ' ' || c == '\t');
            }

            if (onlyWhitespace)
                return false;
            if (isTypingAQuote
                && start.Row == end.Row
                && start.Column + 1 == end.Column
                && LanguageSupport.IsQuote(Strings.Utf16Slice(model.LineContent(start.Row), start.Column, end.Column)))
                return false;
        }

        return true;
    }

    private static EditOperation SurroundSelectionType(
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch
    )
    {
        var close = lang.SurroundingClose(ch) ?? "";
        var commands = selections
            .Select(selection => (IEditCommand?)new SurroundSelectionCommand(selection.Range, ch, close))
            .ToList();

        return EditExecutor.ExecuteCommands(model, selections, commands, EditOperationType.Other, true, true);
    }

    // Electric characters

    private static EditOperation? ElectricChar(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        IReadOnlyList<Selection> selections,
        string ch,
        EditOperationType prev
    )
    {
        if (selections.Count != 1)
            return null;
        var selection = selections[0];

        if (!LanguageIndentation.IsElectricCharacter(lang, ch) || !selection.IsEmpty)
            return null;
        var position = selection.Head;
        var close = LanguageIndentation.OnElectricCharacter(lang, model, ch, position);

        if (close is null)
            return null;
        var brackets = Brackets.Configured(lang.Config);

        if (brackets is null)
            return null;
        var line = model.LineContent(position.Row);
        var lineWithCh = line + ch;
        var endColumn = 0;
        var start = Math.Max(lineWithCh.Length - close.Length, 0);

        for (var i = start; i >= 0; i--)
        {
            if (lineWithCh.AsSpan(i).StartsWith(close, StringComparison.Ordinal))
            {
                endColumn = i;

                break;
            }
        }

        var matched = Brackets.FindMatchingBracketUp(
            model,
            brackets,
            close,
            new TextPosition(position.Row, endColumn),
            lang.IsSkippable
        );

        if (matched is null)
            return null;
        if (matched.Value.Start.Row == position.Row)
            return null;
        var matchLine = model.LineContent(matched.Value.Start.Row);
        var newIndentation = config.NormalizeIndentation(Strings.LeadingWhitespace(matchLine));
        var firstNonBlank = Strings.FirstNonWhitespaceIndex(line) ?? position.Column;
        var prefix = Strings.Utf16Slice(line, Math.Min(firstNonBlank, position.Column), Math.Max(firstNonBlank, position.Column));
        var typeText = newIndentation + prefix + ch;
        var kind = EditHelpers.TypingOperation(typeText, prev);
        var commands = new List<IEditCommand?>
        {
            ReplaceCommand.Boxed(new TextRange(new TextPosition(position.Row, 0), position), typeText),
        };

        return EditExecutor.ExecuteCommands(model, selections, commands, kind, false, true);
    }

    // Commands

    private static AutoClosedPair AutoClosedFromRange(TextRange range, int openLen, int closeLen)
    {
        var end = range.End;

        return new AutoClosedPair(
            new TextRange(new TextPosition(range.Start.Row, Math.Max(end.Column - closeLen, 0)), end),
            new TextRange(new TextPosition(range.Start.Row, Math.Max(end.Column - (openLen + closeLen), 0)), end)
        );
    }

    private sealed class TypeWithAutoClosingCommand : IEditCommand
    {
        private readonly TextRange _range;
        private readonly string _text;
        private readonly int _openLen;
        private readonly int _closeLen;

        public TypeWithAutoClosingCommand(TextRange range, string open, bool insertOpen, string close)
        {
            _range = range;
            _text = insertOpen ? open + close : close;
            _openLen = open.Length;
            _closeLen = close.Length;
        }

        public void EditOperations(ICursorModel model, EditBuilder builder) => builder.AddEdit(_range, _text);

        public Selection ComputeCursorState(CursorStateHelper helper)
        {
            var end = helper.InverseEditRanges[0].End;

            return Selection.Collapsed(new TextPosition(end.Row, Math.Max(end.Column - _closeLen, 0)));
        }

        public AutoClosedPair? AutoClosed(CursorStateHelper helper) =>
            AutoClosedFromRange(helper.InverseEditRanges[0], _openLen, _closeLen);
    }

    private sealed class TypeWithIndentationAndAutoClosingCommand(
        TextRange indentRange,
        string indentText,
        TextRange selectionRange,
        string open,
        string close) : IEditCommand
    {
        private static TextRange Union(CursorStateHelper helper)
        {
            var inverse = helper.InverseEditRanges;
            var first = inverse[0];

            if (inverse.Count > 1)
            {
                var second = inverse[1];

                return new TextRange(
                    first.Start<second.Start ? first.Start : second.Start,
                    first.End> second.End ? first.End : second.End
                );
            }

            return first;
        }

        public void EditOperations(ICursorModel model, EditBuilder builder)
        {
            builder.AddEdit(indentRange, indentText);
            builder.AddEdit(selectionRange, open + close);
        }

        public Selection ComputeCursorState(CursorStateHelper helper)
        {
            var end = helper.InverseEditRanges[0].End;

            return Selection.Collapsed(new TextPosition(end.Row, end.Column + open.Length));
        }

        public AutoClosedPair? AutoClosed(CursorStateHelper helper) =>
            AutoClosedFromRange(Union(helper), open.Length, close.Length);
    }

    private sealed class SurroundSelectionCommand(TextRange range, string before, string after) : IEditCommand
    {
        public void EditOperations(ICursorModel model, EditBuilder builder)
        {
            var start = range.Start;
            var end = range.End;
            builder.AddEdit(new TextRange(start, start), before);
            if (after.Length == 0)
                builder.AddNoop(end);
            else
                builder.AddEdit(new TextRange(end, end), after);
        }

        public Selection ComputeCursorState(CursorStateHelper helper)
        {
            var inverse = helper.InverseEditRanges;
            var first = inverse[0];
            var second = inverse.Count > 1 ? inverse[1] : first;

            return new Selection(
                first.End,
                new TextPosition(second.End.Row, Math.Max(second.End.Column - after.Length, 0))
            );
        }
    }
}
