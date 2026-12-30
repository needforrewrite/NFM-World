using System.Numerics;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Reactor.CodeEditing;

public sealed partial class CodeEditor
{
    private const int MaxBracketCursors = 32;
    private const int MatchesLimit = 19_999;

    private static string? _lastCopiedText;
    private static bool _lastCopiedFromEmpty;
    private static List<string>? _lastCopiedMultiCursor;

    private sealed class MultiCursorSession
    {
        public required IReadOnlyList<Selection> Selections { get; init; }
        public required bool WholeWord { get; init; }
        public required bool MatchCase { get; init; }
    }

    private sealed class ViewCursorModel(ViewLines lines) : ICursorModel
    {
        public int LineCount => Math.Max(1, lines.LineCount);
        public string LineContent(int row) => lines.LineContent(row);
        public int LineMaxColumn(int row) => lines.LineContent(row).Length;
    }

    private long? UndoGroup(EditOperationType kind) => kind switch
    {
        EditOperationType.TypingOther or EditOperationType.TypingFirstSpace or EditOperationType.TypingConsecutiveSpace => 1,
        EditOperationType.DeletingLeft => 2,
        EditOperationType.DeletingRight => 3,
        _ => null,
    };

    private static bool SelectionsEqual(IReadOnlyList<Selection> a, IReadOnlyList<Selection> b)
    {
        if (a.Count != b.Count)
            return false;

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
                return false;
        }

        return true;
    }

    private static SingleCursorState MapState(SingleCursorState state, Func<TextPosition, TextPosition> f) => new()
    {
        SelectionStart = new TextRange(f(state.SelectionStart.Start), f(state.SelectionStart.End)),
        SelectionStartKind = state.SelectionStartKind,
        SelectionStartLeftoverVisibleColumns = state.SelectionStartLeftoverVisibleColumns,
        Position = f(state.Position),
        LeftoverVisibleColumns = state.LeftoverVisibleColumns,
    };

    /// <summary>Executes <paramref name="command"/>; returns whether the editor handled it.</summary>
    internal bool TryExecuteCommand(EditorCommand command)
    {
        switch (command)
        {
            case EditorCommand.CursorLeft: return MoveCursors(MoveCommand.Left, false);
            case EditorCommand.CursorLeftSelect: return MoveCursors(MoveCommand.Left, true);
            case EditorCommand.CursorRight: return MoveCursors(MoveCommand.Right, false);
            case EditorCommand.CursorRightSelect: return MoveCursors(MoveCommand.Right, true);
            case EditorCommand.CursorUp: return MoveCursors(MoveCommand.Up, false);
            case EditorCommand.CursorUpSelect: return MoveCursors(MoveCommand.Up, true);
            case EditorCommand.CursorDown: return MoveCursors(MoveCommand.Down, false);
            case EditorCommand.CursorDownSelect: return MoveCursors(MoveCommand.Down, true);
            case EditorCommand.CursorWordLeft: return MoveCursors(MoveCommand.WordLeft, false);
            case EditorCommand.CursorWordLeftSelect: return MoveCursors(MoveCommand.WordLeft, true);
            case EditorCommand.CursorWordRight: return MoveCursors(MoveCommand.WordRight, false);
            case EditorCommand.CursorWordRightSelect: return MoveCursors(MoveCommand.WordRight, true);
            case EditorCommand.CursorWordPartLeft: return MoveCursors(MoveCommand.WordPartLeft, false);
            case EditorCommand.CursorWordPartLeftSelect: return MoveCursors(MoveCommand.WordPartLeft, true);
            case EditorCommand.CursorWordPartRight: return MoveCursors(MoveCommand.WordPartRight, false);
            case EditorCommand.CursorWordPartRightSelect: return MoveCursors(MoveCommand.WordPartRight, true);
            case EditorCommand.CursorHome: return MoveCursors(MoveCommand.Home, false);
            case EditorCommand.CursorHomeSelect: return MoveCursors(MoveCommand.Home, true);
            case EditorCommand.CursorEnd: return MoveCursors(MoveCommand.End, false);
            case EditorCommand.CursorEndSelect: return MoveCursors(MoveCommand.End, true);
            case EditorCommand.CursorTop: return MoveCursors(MoveCommand.Top, false);
            case EditorCommand.CursorTopSelect: return MoveCursors(MoveCommand.Top, true);
            case EditorCommand.CursorBottom: return MoveCursors(MoveCommand.Bottom, false);
            case EditorCommand.CursorBottomSelect: return MoveCursors(MoveCommand.Bottom, true);
            case EditorCommand.CursorPageUp: return MoveCursors(MoveCommand.PageUp, false);
            case EditorCommand.CursorPageUpSelect: return MoveCursors(MoveCommand.PageUp, true);
            case EditorCommand.CursorPageDown: return MoveCursors(MoveCommand.PageDown, false);
            case EditorCommand.CursorPageDownSelect: return MoveCursors(MoveCommand.PageDown, true);
            case EditorCommand.SelectAll:
                Movement.SelectAll(_snapshot.Rope, _cursors);
                CursorsChanged(false);

                return true;
            case EditorCommand.ExpandLineSelection:
                Movement.ExpandLineSelection(_snapshot.Rope, _cursors);
                CursorsChanged(true);

                return true;
            case EditorCommand.AddCursorAbove:
                Movement.AddCursorAbove(BuildCursorConfig(), _snapshot.Rope, _cursors);
                CursorsChanged(true);

                return true;
            case EditorCommand.AddCursorBelow:
                Movement.AddCursorBelow(BuildCursorConfig(), _snapshot.Rope, _cursors);
                CursorsChanged(true);

                return true;
            case EditorCommand.RemoveSecondaryCursors:

                return RemoveSecondaryCursorsCore();
            case EditorCommand.DeleteLeft:
                DeleteLeft();

                return true;
            case EditorCommand.DeleteRight:
                RunEdit(() => Typing.DeleteRight(BuildCursorConfig(), _snapshot.Rope, _cursors, _prevEditKind));

                return true;
            case EditorCommand.DeleteWordLeft:
                RunEdit(() => Typing.DeleteWordLeft(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.DeleteWordRight:
                RunEdit(() => Typing.DeleteWordRight(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.DeleteAllLeft:
                RunEdit(() => Typing.DeleteAllLeft(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.Tab:
                _hookSuggestionAccepted = false;
                AcceptSuggestionIfOpen();

                if (_hookSuggestionAccepted)
                    return true;
                Apply(WithLanguage((config, rope, cursors, lang) =>
                    LanguageTyping.TabWithLanguage(config, rope, cursors, lang)));

                return true;
            case EditorCommand.Outdent:
                RunEdit(() => Typing.Outdent(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.Newline:
                _hookSuggestionAccepted = false;
                AcceptSuggestionIfOpen();

                if (_hookSuggestionAccepted)
                    return true;
                Apply(WithLanguage((config, rope, cursors, lang) =>
                    LanguageTyping.LineBreakWithLanguage(config, rope, cursors, lang)));

                return true;
            case EditorCommand.IndentLines:
                RunEdit(() => Lines.IndentLines(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.OutdentLines:
                RunEdit(() => Lines.OutdentLines(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.MoveLinesUp:
                RunEdit(() => Lines.MoveLinesUp(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.MoveLinesDown:
                RunEdit(() => Lines.MoveLinesDown(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.CopyLinesUp:
                RunEdit(() => Lines.CopyLinesUp(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.CopyLinesDown:
                RunEdit(() => Lines.CopyLinesDown(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.DeleteLines:
                RunEdit(() => Lines.DeleteLines(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.InsertLineAfter:
                RunEdit(() => Lines.InsertLineBelow(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.InsertLineBefore:
                RunEdit(() => Lines.InsertLineAbove(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.Undo:

                if (!UseLocalHistory)
                    return false;
                Undo();

                return true;
            case EditorCommand.Redo:

                if (!UseLocalHistory)
                    return false;
                Redo();

                return true;
            case EditorCommand.Copy:
                CopySelectionToClipboard();

                return true;
            case EditorCommand.Cut:
                if (CopySelectionToClipboard())
                    RunEdit(() => Typing.Cut(BuildCursorConfig(), _snapshot.Rope, _cursors));

                return true;
            case EditorCommand.Paste:
                PasteFromClipboard();

                return true;
            case EditorCommand.Fold:
                Fold();

                return true;
            case EditorCommand.Unfold:
                Unfold();

                return true;
            case EditorCommand.FoldAll:
                FoldAll();

                return true;
            case EditorCommand.UnfoldAll:
                UnfoldAll();

                return true;
            case EditorCommand.ToggleFold:
                ToggleFold();

                return true;
            case EditorCommand.AddSelectionToNextFindMatch:
                AddSelectionToNextFindMatch();

                return true;
            case EditorCommand.MoveSelectionToNextFindMatch:
                MoveSelectionToNextFindMatch();

                return true;
            case EditorCommand.SelectAllOccurrences:
                SelectAllOccurrences();

                return true;
            case EditorCommand.JumpToBracket:
                JumpToBracket();

                return true;
            case EditorCommand.SelectToBracket:
                SelectToBracket();

                return true;
            default:
                _hookCommandHandled = false;
                HandleExtensionCommand(command);

                return _hookCommandHandled;
        }
    }

    /// <summary>Types <paramref name="text"/> at every cursor, as if from the keyboard.</summary>
    public void TypeText(string text)
    {
        if (text.Length == 0)
            return;
        if (text.Length == 1)
            CommitSuggestionOnCharacter(text[0]);
        var operation = WithLanguage((config, rope, cursors, lang) =>
            LanguageTyping.TypeWithLanguage(config, rope, cursors, text, _prevEditKind, lang));
        Apply(operation);
        OnTextTypedExtension(text);
    }

    private void Apply(EditOperation operation, bool isFollowUp = false)
    {
        OnBeforeApplyEdit();

        if (operation.Edits.Count == 0)
        {
            if (operation.SelectionsAfter.Count > 0 && !SelectionsEqual(operation.SelectionsAfter, _cursors.Selections))
            {
                _cursors.SetSelections(operation.SelectionsAfter);
                CursorsChanged(true);
            }

            return;
        }

        if (ReadOnly)
            return;
        if (!isFollowUp)
            EditStarted?.Invoke();
        var snapshot = _snapshot;
        var edits = new List<(OffsetRange Range, string Text)>(operation.Edits.Count);

        foreach (var (range, text) in operation.Edits)
        {
            edits.Add(
                (
                new OffsetRange(
                    snapshot.Rope.PositionToOffset(range.Start),
                    snapshot.Rope.PositionToOffset(range.End)
                ),
                text)
            );
        }

        var before = _cursors.Selections.ToArray();
        var after = operation.SelectionsAfter.ToArray();
        var group = UndoGroup(operation.Kind);
        _deferTextChanged++;
        if (operation.PushStackElementBefore)
            _model.PushStackElement();
        var patch = _model.EditFrom(edits, group, this);

        if (patch is null)
        {
            _deferTextChanged--;

            return;
        }

        _model.SetUndoMetadata(before, after);
        if (operation.PushStackElementAfter)
            _model.PushStackElement();
        _deferTextChanged--;
        _cursors.TrackAutoClosed(snapshot.Rope, operation.Edits, operation.AutoClosed);
        _snapshot = _model.Snapshot();
        _cursors.SetSelections(operation.SelectionsAfter);
        _cursors.Validate(_snapshot.Rope);
        _prevEditKind = operation.Kind;
        CursorsChanged(true);
        if (_deferTextChanged == 0)
            TextChanged?.Invoke(Value);
        if (operation.FollowUp is { } followUp)
            Apply(followUp, true);
    }

    private void RunEdit(Func<EditOperation> operation)
    {
        var op = operation();
        Apply(op);
    }

    private void DeleteLeft()
    {
        var operation = WithLanguage((config, rope, cursors, lang) =>
            LanguageTyping.DeleteLeftWithLanguage(config, rope, cursors, _prevEditKind, lang));
        Apply(operation);
        OnDeleteLeftExtension();
    }

    private bool RemoveSecondaryCursorsCore()
    {
        _hookPopupClosed = false;
        CloseExtensionPopups();

        if (_hookPopupClosed)
            return true;
        var primary = _cursors.Primary;

        if (_cursors.All.Count > 1)
        {
            _cursors.SetStates([primary]);
        }
        else if (primary.HasSelection)
        {
            _cursors.SetStates([SingleCursorState.FromPosition(primary.Position)]);
        }
        else
        {
            return false;
        }

        CursorsChanged(true);

        return true;
    }

    private bool MoveCursors(MoveCommand command, bool select)
    {
        _hookMoveHandled = false;
        HandleMoveCommandInExtension(command, select);

        if (_hookMoveHandled)
            return true;

        SyncViewLines(_lastWrap);
        var config = BuildCursorConfig();
        var page = _layout?.PageRows() ?? 20;
        var before = _cursors.Selections;
        var lines = _viewLines;
        var viewCursors = new CursorCollection();
        viewCursors.SetStates(
            _cursors.All.Select(state => MapState(
                    state,
                    p =>
                    {
                        var (line, column) = lines.ToView(p, false);

                        return new TextPosition(line, column);
                    }
                )
        ).ToList()
        );
        Movement.MoveCursors(config, new ViewCursorModel(lines), viewCursors, command, select, page);
        _cursors.SetStates(viewCursors.All.Select(state => MapState(state, p => lines.ToModel(p.Row, p.Column))).ToList());
        _cursors.Validate(_snapshot.Rope);

        if (command is MoveCommand.PageUp or MoveCommand.PageDown && _layout is { } layout)
        {
            var delta = layout.Metrics.LineHeight * page;
            _scrollTop = command == MoveCommand.PageDown
                ? _scrollTop + delta
                : MathF.Max(_scrollTop - delta, 0f);
        }

        _prevEditKind = null;
        if (!SelectionsEqual(_cursors.Selections, before))
            _model.PushStackElement();
        CursorsChanged(true);

        return true;
    }

    // ----- Undo / clipboard ----------------------------------------------------

    /// <summary>Undoes the model's last undo step, restoring the cursors it was made with.</summary>
    public void Undo()
    {
        if (ReadOnly || !_model.CanUndo)
            return;
        EditStarted?.Invoke();
        _prevEditKind = null;
        _deferTextChanged++;
        var undone = _model.Undo(this);
        _deferTextChanged--;
        if (undone)
            TextChanged?.Invoke(Value);
    }

    /// <summary>Redoes the model's last undone step.</summary>
    public void Redo()
    {
        if (ReadOnly || !_model.CanRedo)
            return;
        EditStarted?.Invoke();
        _prevEditKind = null;
        _deferTextChanged++;
        var redone = _model.Redo(this);
        _deferTextChanged--;
        if (redone)
            TextChanged?.Invoke(Value);
    }

    private bool CopySelectionToClipboard()
    {
        var config = BuildCursorConfig();
        var (text, fromEmpty, perCursor) = Typing.CopyText(config, _snapshot.Rope, _cursors);

        if (text.Length == 0 && !fromEmpty)
            return false;
        List<string>? multi = perCursor.Count > 1 ? perCursor : null;
        _lastCopiedText = text;
        _lastCopiedFromEmpty = fromEmpty;
        _lastCopiedMultiCursor = multi;
        TextInput.DefaultSetClipboardText?.Invoke(text);

        return true;
    }

    private void PasteFromClipboard()
    {
        if (ReadOnly)
            return;
        var raw = TextInput.DefaultGetClipboardText?.Invoke();

        if (raw is null)
            return;
        var text = LineEndings.Normalize(raw);
        var fromEmpty = false;
        List<string>? multi = null;

        if (_lastCopiedText is not null && raw == _lastCopiedText)
        {
            fromEmpty = _lastCopiedFromEmpty;
            multi = _lastCopiedMultiCursor;
        }

        var config = BuildCursorConfig();
        Apply(Typing.Paste(config, _snapshot.Rope, _cursors, text, fromEmpty, multi));
    }

    // ----- Folding -------------------------------------------------------------

    /// <summary>Collapses the innermost expanded region containing each cursor.</summary>
    public void Fold()
    {
        var buffer = _model.Buffer;
        var rows = _cursors.Selections.Select(selection => selection.Head.Row).ToList();
        var collapsed = _folds.CollapsedRows(buffer);

        foreach (var row in rows)
        {
            FoldRange? candidate = null;

            foreach (var range in _folds.Ranges)
            {
                if (range.StartRow > row || row > range.EndRow)
                    continue;
                if (collapsed.Any(item => item.Start == range.StartRow))
                    continue;
                if (candidate is null || range.StartRow > candidate.Value.StartRow)
                    candidate = range;
            }

            if (candidate is { } chosen)
                _folds.Collapse(buffer, chosen.StartRow, chosen.EndRow);
        }

        AfterFoldChange();
    }

    /// <summary>Expands collapsed regions at or containing each cursor's row.</summary>
    public void Unfold()
    {
        var buffer = _model.Buffer;
        var rows = _cursors.Selections.Select(selection => selection.Head.Row).ToList();

        foreach (var (start, end) in _folds.CollapsedRows(buffer))
        {
            if (rows.Any(row => start <= row && row <= end))
                _folds.Expand(buffer, start);
        }

        AfterFoldChange();
    }

    /// <summary>Toggles the region starting at <paramref name="row"/> (gutter chevron click).</summary>
    public void ToggleFoldAt(int row)
    {
        var buffer = _model.Buffer;
        if (!_folds.Expand(buffer, row) && _folds.RangeStartingAt(row) is { } range)
            _folds.Collapse(buffer, range.StartRow, range.EndRow);
        AfterFoldChange();
    }

    /// <summary>Collapses every foldable region.</summary>
    public void FoldAll()
    {
        _folds.CollapseAll(_model.Buffer);
        AfterFoldChange();
    }

    /// <summary>Expands every collapsed region.</summary>
    public void UnfoldAll()
    {
        _folds.ExpandAll();
        AfterFoldChange();
    }

    private void ToggleFold()
    {
        var row = _cursors.Primary.Position.Row;
        var collapsed = _folds.CollapsedRows(_model.Buffer);

        foreach (var (start, end) in collapsed)
        {
            if (start <= row && row <= end)
            {
                ToggleFoldAt(start);

                return;
            }
        }

        Fold();
    }

    private void AfterFoldChange()
    {
        SyncViewLines(_lastWrap);
        var collapsed = _folds.CollapsedRows(_model.Buffer);

        TextPosition Fix(TextPosition p)
        {
            foreach (var (start, end) in collapsed)
            {
                if (start < p.Row && p.Row <= end)
                    return new TextPosition(start, _snapshot.Rope.LineLength(start));
            }

            return p;
        }

        var selections = _cursors.Selections
            .Select(selection => new Selection(Fix(selection.Anchor), Fix(selection.Head)))
            .ToList();
        _cursors.SetSelections(selections);
        _cursors.Validate(_snapshot.Rope);
        CursorsChanged(true);
    }

    // ----- Bracket matching ----------------------------------------------------

    private static bool RangeContains(TextRange range, TextPosition position) =>
        range.Start <= position && position <= range.End;

    private (TextRange Open, TextRange Close)? BracketPair(TextPosition position)
    {
        var language = _model.Language;

        if (language is null)
            return null;
        var rope = _snapshot.Rope;

        bool Skippable(TextPosition p)
        {
            if (p.Row < 0 || p.Row >= rope.LineCount)
                return false;
            var offset = rope.PositionToOffset(p);

            if (offset >= rope.Length)
                return false;

            return _model.TokenTypeAt(offset) != StandardTokenType.Other;
        }

        return Brackets.MatchingBracket(rope, language.Configuration, position, Skippable);
    }

    /// <summary>Re-highlights the bracket pairs next to the cursors.</summary>
    private void UpdateBracketHighlights()
    {
        var ranges = new List<TextRange>();
        var selections = _cursors.Selections;

        if (_options.MatchBrackets && selections.Count <= MaxBracketCursors)
        {
            foreach (var selection in selections)
            {
                if (!selection.IsEmpty)
                    continue;
                var head = selection.Head;

                if (BracketPair(head) is { } pair
                    && (RangeContains(pair.Open, head) || RangeContains(pair.Close, head)))
                {
                    ranges.Add(pair.Open);
                    ranges.Add(pair.Close);
                }
            }
        }

        ranges.Sort((a, b) =>
            {
                var start = a.Start.CompareTo(b.Start);

                return start != 0 ? start : a.End.CompareTo(b.End);
            }
        );
        var unique = new List<TextRange>();

        foreach (var range in ranges)
        {
            if (unique.Count == 0 || unique[^1] != range)
                unique.Add(range);
        }

        var old = _bracketDecorations;
        _bracketDecorations = [];

        if (old.Count == 0 && unique.Count == 0)
            return;
        var rope = _snapshot.Rope;
        var colors = _theme.Colors;
        var additions = unique.Select(range => (
            new OffsetRange(rope.PositionToOffset(range.Start), rope.PositionToOffset(range.End)),
            new DecorationOptions
            {
                Background = colors.BracketMatchBackground,
                Border = colors.BracketMatchBorder,
                Stickiness = Stickiness.NeverGrowsWhenTypingAtEdges,
            }));
        _bracketDecorations = _model.DeltaDecorations(this, old, additions);
    }

    /// <summary>Moves each cursor to the matching bracket (Monaco <c>editor.action.jumpToBracket</c>).</summary>
    public void JumpToBracket()
    {
        var selections = _cursors.Selections.Select(selection =>
            {
                var position = selection.Start;
                TextPosition? target = null;

                if (BracketPair(position) is { } pair)
                {
                    if (RangeContains(pair.Open, position) && !RangeContains(pair.Close, position))
                        target = pair.Close.Start;
                    else if (RangeContains(pair.Close, position))
                        target = pair.Open.Start;
                    else
                        target = pair.Close.Start;
                }

                return Selection.Collapsed(target ?? position);
            }
        ).ToList();
        SetSelections(selections);
    }

    /// <summary>Selects to the matching bracket, brackets included.</summary>
    public void SelectToBracket()
    {
        var selections = _cursors.Selections.Select(selection =>
            {
                if (BracketPair(selection.Start) is { } pair)
                    return new Selection(pair.Open.Start, pair.Close.End);

                return selection;
            }
        ).ToList();
        SetSelections(selections);
    }

    // ----- Multi-cursor --------------------------------------------------------

    private OffsetRange SelectionRange(Selection selection)
    {
        var rope = _snapshot.Rope;

        return new OffsetRange(
            rope.PositionToOffset(selection.Start),
            rope.PositionToOffset(selection.End)
        );
    }

    private Selection WordSelection(Selection selection)
    {
        if (!selection.IsEmpty)
            return selection;
        var config = BuildCursorConfig();
        var rope = _snapshot.Rope;

        if (Word.WordAt(config, rope, selection.Head) is not { } word)
            return selection;
        var range = new OffsetRange(rope.PositionToOffset(word.Start), rope.PositionToOffset(word.End));

        if (range.IsEmpty)
            return selection;
        var text = rope.TextForRange(range);

        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
                return new Selection(word.Start, word.End);
        }

        return selection;
    }

    private (bool WholeWord, bool MatchCase) SessionOptions(bool fromWord)
    {
        if (fromWord)
            return (true, true);
        QueryFindStateForMultiCursor();

        if (_findVisibleForMultiCursor)
            return (_findWholeWordForMultiCursor, _findMatchCaseForMultiCursor);

        return (false, true);
    }

    private MultiCursorSession? CurrentSession() =>
        _multiCursor is not null && SelectionsEqual(_multiCursor.Selections, _cursors.Selections)
            ? _multiCursor
            : null;

    private bool ExpandEmptySelections()
    {
        var selections = _cursors.Selections;

        if (selections.All(selection => !selection.IsEmpty))
            return false;
        var expanded = selections.Select(WordSelection).ToList();
        var fromWord = selections.Count == 1 || selections.All(selection => selection.IsEmpty);
        var (wholeWord, matchCase) = SessionOptions(fromWord);
        SetSelections(expanded);
        _multiCursor = new MultiCursorSession
        {
            Selections = _cursors.Selections,
            WholeWord = wholeWord,
            MatchCase = matchCase,
        };

        return true;
    }

    private string? SharedSelectionText(bool matchCase)
    {
        var rope = _snapshot.Rope;
        string? first = null;

        foreach (var selection in _cursors.Selections)
        {
            var text = rope.TextForRange(SelectionRange(selection));

            if (first is null)
            {
                first = text;

                continue;
            }

            var same = matchCase
                ? text == first
                : text.ToLowerInvariant() == first.ToLowerInvariant();

            if (!same)
                return null;
        }

        return !string.IsNullOrEmpty(first) ? first : null;
    }

    private OffsetRange? NextOccurrence(int after, bool wholeWord, bool matchCase)
    {
        if (SharedSelectionText(matchCase) is not { } text)
            return null;
        var parameters = new SearchParams(
            text,
            false,
            matchCase,
            wholeWord ? _options.WordSeparators : null
        );
        var data = parameters.Parse();

        if (data is null)
            return null;

        return Search.FindNext(_snapshot.Rope, data, after);
    }

    private (bool WholeWord, bool MatchCase) SessionFlags()
    {
        if (CurrentSession() is { } session)
            return (session.WholeWord, session.MatchCase);

        return SessionOptions(false);
    }

    /// <summary>Selects the word, or adds the next occurrence of the selection (Monaco <c>addSelectionToNextFindMatch</c>).</summary>
    public void AddSelectionToNextFindMatch()
    {
        if (ExpandEmptySelections())
            return;
        var (wholeWord, matchCase) = SessionFlags();
        var selections = _cursors.Selections;

        if (selections.Count == 0)
            return;
        var last = selections[^1];
        var after = SelectionRange(last).End;

        if (NextOccurrence(after, wholeWord, matchCase) is not { } found)
            return;

        foreach (var selection in selections)
        {
            if (SelectionRange(selection) == found)
                return;
        }

        var rope = _snapshot.Rope;
        var next = selections.ToList();
        next.Add(new Selection(rope.OffsetToPosition(found.Start), rope.OffsetToPosition(found.End)));
        SetSelections(next);
        _multiCursor = new MultiCursorSession
        {
            Selections = _cursors.Selections,
            WholeWord = wholeWord,
            MatchCase = matchCase,
        };
    }

    /// <summary>Moves the last selection to the next occurrence.</summary>
    public void MoveSelectionToNextFindMatch()
    {
        if (ExpandEmptySelections())
            return;
        var (wholeWord, matchCase) = SessionFlags();
        var selections = _cursors.Selections.ToList();

        if (selections.Count == 0)
            return;
        var last = selections[^1];
        var after = SelectionRange(last).End;

        if (NextOccurrence(after, wholeWord, matchCase) is not { } found)
            return;
        var rope = _snapshot.Rope;
        selections[^1] = new Selection(rope.OffsetToPosition(found.Start), rope.OffsetToPosition(found.End));
        SetSelections(selections);
        _multiCursor = new MultiCursorSession
        {
            Selections = _cursors.Selections,
            WholeWord = wholeWord,
            MatchCase = matchCase,
        };
    }

    /// <summary>Selects every occurrence of the selection or word at the cursor; the primary stays first.</summary>
    public void SelectAllOccurrences()
    {
        var primary = _cursors.Primary.Selection;
        var fromWord = primary.IsEmpty;
        primary = WordSelection(primary);

        if (primary.IsEmpty)
            return;
        var (wholeWord, matchCase) = SessionOptions(fromWord);
        var rope = _snapshot.Rope;
        var primaryRange = SelectionRange(primary);
        QueryFindStateForMultiCursor();
        SearchParams parameters;

        if (_findVisibleForMultiCursor && !fromWord)
        {
            parameters = new SearchParams(
                _findQueryForMultiCursor,
                _findRegexForMultiCursor,
                _findMatchCaseForMultiCursor,
                _findWholeWordForMultiCursor ? _options.WordSeparators : null
            );
        }
        else
        {
            parameters = new SearchParams(
                rope.TextForRange(primaryRange),
                false,
                matchCase,
                wholeWord ? _options.WordSeparators : null
            );
        }

        var data = parameters.Parse();

        if (data is null)
            return;
        var matches = Search.FindMatches(rope, data, new OffsetRange(0, rope.Length), MatchesLimit);
        var selections = new List<Selection> { primary };

        foreach (var match in matches)
        {
            if (match == primaryRange)
                continue;
            selections.Add(new Selection(rope.OffsetToPosition(match.Start), rope.OffsetToPosition(match.End)));
        }

        SetSelections(selections);
        _multiCursor = null;
    }

    private bool HasSelection => _cursors.Selections.Any(selection => !selection.IsEmpty);

    private void CloseContextMenu() => _contextMenu.Hide();
}
