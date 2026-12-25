namespace NFMWorld.Library.Test.CodeEditing;

using NFMWorld.Reactor.CodeEditing;

/// <summary>One <c>(startIndex, type)</c> token per entry, as in Monaco's indentation tests.</summary>
public sealed class CursorTokenizer
{
    private enum Kind
    {
        None,
        AutoClosing,
        Fixed,
    }

    private readonly Kind _kind;
    private readonly List<List<(int Start, StandardTokenType Type)>> _fixed;

    private CursorTokenizer(Kind kind, List<List<(int Start, StandardTokenType Type)>>? fixedTokens = null)
    {
        _kind = kind;
        _fixed = fixedTokens ?? [];
    }

    public static CursorTokenizer None { get; } = new(Kind.None);

    public static CursorTokenizer AutoClosing { get; } = new(Kind.AutoClosing);

    public static CursorTokenizer Fixed(List<List<(int Start, StandardTokenType Type)>> lines) =>
        new(Kind.Fixed, lines);

    public List<List<StandardTokenType>> Tokenize(IReadOnlyList<string> lines)
    {
        if (_kind == Kind.None)
            return lines.Select(l => Enumerable.Repeat(StandardTokenType.Other, l.Length).ToList()).ToList();

        if (_kind == Kind.AutoClosing)
        {
            State state = new BaseState(null);
            var result = new List<List<StandardTokenType>>();

            foreach (var line in lines)
            {
                var (types, next) = TokenizeAutoClosingLine(line, state);
                state = next;
                result.Add(types);
            }

            return result;
        }

        var fixedResult = new List<List<StandardTokenType>>();

        for (var row = 0; row < lines.Count; row++)
        {
            var line = lines[row];
            var len = line.Length;
            var types = Enumerable.Repeat(StandardTokenType.Other, len).ToList();

            if (row < _fixed.Count)
            {
                var lineTokens = _fixed[row];

                for (var i = 0; i < lineTokens.Count; i++)
                {
                    var start = lineTokens[i].Start;
                    var end = i + 1 < lineTokens.Count ? Math.Min(lineTokens[i + 1].Start, len) : len;
                    for (var t = start; t < end && t < types.Count; t++)
                        types[t] = lineTokens[i].Type;
                }
            }

            fixedResult.Add(types);
        }

        return fixedResult;
    }

    private abstract record State;

    private sealed record BaseState(State? Parent) : State;

    private sealed record StrState(char Quote, State Parent) : State;

    private sealed record BlockCommentState(State Parent) : State;

    private static (List<StandardTokenType> Types, State Next) TokenizeAutoClosingLine(string line, State state)
    {
        var chars = line.ToCharArray();
        var types = new List<StandardTokenType>();
        var i = 0;

        void Emit(int len, StandardTokenType type)
        {
            var end = Math.Min(i + len, chars.Length);

            for (var k = i; k < end; k++)
            {
                types.Add(type);
                if (char.IsHighSurrogate(chars[k]) && k + 1 < chars.Length && char.IsLowSurrogate(chars[k + 1]))
                    types.Add(type);
            }

            i = end;
        }

        bool StartsWith(char a, char b) => i + 1 < chars.Length && chars[i] == a && chars[i + 1] == b;

        while (i < chars.Length)
        {
            switch (state)
            {
                case BaseState baseState:
                {
                    var rest = chars.AsSpan(i);
                    var run = 0;
                    while (run < rest.Length && rest[run] is not ('\'' or '"' or '`' or '{' or '}' or '/'))
                        run++;

                    if (run > 0)
                    {
                        Emit(run, StandardTokenType.Other);
                    }
                    else if (rest[0] is '\'' or '"' or '`')
                    {
                        var ch = rest[0];
                        Emit(1, StandardTokenType.String);
                        state = new StrState(ch, state);
                    }
                    else if (rest[0] == '{')
                    {
                        Emit(1, StandardTokenType.Other);
                        state = new BaseState(state);
                    }
                    else if (rest[0] == '}')
                    {
                        Emit(1, StandardTokenType.Other);
                        state = baseState.Parent ?? new BaseState(null);
                    }
                    else if (StartsWith('/', '/'))
                    {
                        Emit(rest.Length, StandardTokenType.Comment);
                    }
                    else if (StartsWith('/', '*'))
                    {
                        Emit(2, StandardTokenType.Comment);
                        state = new BlockCommentState(state);
                    }
                    else
                    {
                        Emit(1, StandardTokenType.Other);
                    }

                    break;
                }
                case StrState strState:
                {
                    var rest = chars.AsSpan(i);
                    var run = 0;
                    while (run < rest.Length && rest[run] is not ('\\' or '\'' or '"' or '`' or '$'))
                        run++;

                    if (run > 0)
                    {
                        Emit(run, StandardTokenType.String);
                    }
                    else if (rest[0] == '\\')
                    {
                        Emit(2, StandardTokenType.String);
                    }
                    else if (rest[0] == strState.Quote)
                    {
                        Emit(1, StandardTokenType.String);
                        state = strState.Parent;
                    }
                    else if (StartsWith('$', '{'))
                    {
                        Emit(2, StandardTokenType.Other);
                        state = new BaseState(state);
                    }
                    else
                    {
                        Emit(1, StandardTokenType.Other);
                    }

                    break;
                }
                case BlockCommentState commentState:
                {
                    var rest = chars.AsSpan(i);
                    var run = 0;
                    while (run < rest.Length && rest[run] != '*')
                        run++;

                    if (run > 0)
                    {
                        // Monaco's test tokenizer marks block comment bodies as strings.
                        Emit(run, StandardTokenType.String);
                    }
                    else if (StartsWith('*', '/'))
                    {
                        Emit(2, StandardTokenType.Comment);
                        state = commentState.Parent;
                    }
                    else
                    {
                        Emit(1, StandardTokenType.Other);
                    }

                    break;
                }
            }
        }

        return (types, state);
    }
}

/// <summary>Monaco 1-based position helpers.</summary>
public static class CursorPositions
{
    public static TextPosition Pos(int line, int column) => new(line - 1, column - 1);

    public static Selection Sel(int startLine, int startColumn, int line, int column) =>
        new(Pos(startLine, startColumn), Pos(line, column));

    public static string FmtSel(Selection s) =>
        $"[{s.Anchor.Row + 1},{s.Anchor.Column + 1} -> {s.Head.Row + 1},{s.Head.Column + 1}]";
}

/// <summary>A tiny stand-in for Monaco's <c>withTestCodeEditor</c> plus the commands the tests call.</summary>
public sealed class CursorTestEditor
{
    public TextBuffer Buffer { get; }
    public CursorCollection Cursors { get; set; }
    public CursorConfig Config { get; }
    public EditOperationType? Prev { get; set; }
    public int PageLines { get; set; } = 10;
    public LanguageConfiguration? Language { get; set; }
    public CursorTokenizer Tokenizer { get; set; } = CursorTokenizer.None;

    public CursorTestEditor(string text) : this(text, new CursorConfig())
    {
    }

    public static CursorTestEditor Lines(params string[] lines) => new(string.Join("\n", lines));

    public static CursorTestEditor WithConfig(string text, CursorConfig config) => new(text, config);

    private CursorTestEditor(string text, CursorConfig config)
    {
        Buffer = new TextBuffer(text);
        Cursors = new CursorCollection();
        Config = config;
    }

    public static CursorTestEditor LinesWithConfig(string[] lines, CursorConfig config) =>
        WithConfig(string.Join("\n", lines), config);

    public CursorTestEditor WithLanguage(LanguageConfiguration config)
    {
        Language = config;

        return this;
    }

    public CursorTestEditor WithTokenizer(CursorTokenizer tokenizer)
    {
        Tokenizer = tokenizer;

        return this;
    }

    private List<string> ModelLines()
    {
        var rope = Buffer.Rope;
        var result = new List<string>(rope.LineCount);
        for (var row = 0; row < rope.LineCount; row++)
            result.Add(rope.Line(row));

        return result;
    }

    /// <summary>Runs <paramref name="f"/> with the language context for the current text (null without a language).</summary>
    public T WithLang<T>(Func<LanguageContext?, T> f)
    {
        if (Language is null)
            return f(null);
        var lines = ModelLines();
        var tokens = Tokenizer.Tokenize(lines);

        StandardTokenType At(TextPosition p)
        {
            if (p.Column == 0)
                return StandardTokenType.Other;
            if (p.Row < 0 || p.Row >= tokens.Count)
                return StandardTokenType.Other;
            var line = tokens[p.Row];
            var index = p.Column - 1;

            return index >= 0 && index < line.Count ? line[index] : StandardTokenType.Other;
        }

        StandardTokenType Inserting(TextPosition p, char ch)
        {
            var copy = new List<string>(lines);
            var line = copy[p.Row];
            var column = Math.Min(p.Column, line.Length);
            copy[p.Row] = line.Insert(column, ch.ToString());
            var newTokens = Tokenizer.Tokenize(copy);

            if (p.Row < 0 || p.Row >= newTokens.Count)
                return StandardTokenType.Other;
            var rowTokens = newTokens[p.Row];

            return column < rowTokens.Count ? rowTokens[column] : StandardTokenType.Other;
        }

        var ctx = new LanguageContext(Language, At).WithTokenTypeIfInserting(Inserting);

        return f(ctx);
    }

    // Model

    public string Value => Buffer.Rope.ToString();

    public string Line(int line) => Buffer.Rope.Line(line - 1);

    public int LineCount => Buffer.Rope.LineCount;

    public void ApplyExternalEdit((int StartLine, int StartColumn, int EndLine, int EndColumn) range, string text)
    {
        var rope = Buffer.Rope;
        var start = rope.PositionToOffset(CursorPositions.Pos(range.StartLine, range.StartColumn));
        var end = rope.PositionToOffset(CursorPositions.Pos(range.EndLine, range.EndColumn));
        Buffer.Edit([(new OffsetRange(start, end), text)]);
        Prev = null;
        Cursors.AutoClosedRanges.Clear();
        Cursors.Validate(Buffer.Rope);
    }

    public void SetValue(string text)
    {
        var len = Buffer.Rope.Length;
        Buffer.Edit([(new OffsetRange(0, len), text)]);
        Prev = null;
        Cursors = new CursorCollection();
    }

    // Cursors

    public IReadOnlyList<Selection> Selections => Cursors.Selections;

    public void SetSelections(params Selection[] selections)
    {
        Cursors.SetSelections(selections);
        Cursors.Validate(Buffer.Rope);
    }

    public void SetPosition(int line, int column) =>
        SetSelections(new[] { Selection.Collapsed(CursorPositions.Pos(line, column)) });

    public void SetSelection(Selection selection) => SetSelections(new[] { selection });

    public TextPosition Position => Cursors.Primary.Position;

    public void AssertCursor(int line, int column) =>
        AssertSelections(CursorPositions.Sel(line, column, line, column));

    public void AssertSelection(Selection selection) => AssertSelections(selection);

    public void AssertSelections(params Selection[] expected)
    {
        var actual = string.Join(";", Selections.Select(CursorPositions.FmtSel));
        var wanted = string.Join(";", expected.Select(CursorPositions.FmtSel));
        Microsoft.VisualStudio.TestTools.UnitTesting.Assert.AreEqual(wanted, actual);
    }

    // Navigation

    public void MoveCursors(MoveCommand command, bool select)
    {
        Buffer.PushStackElement();
        Movement.MoveCursors(Config, Buffer.Rope, Cursors, command, select, PageLines);
    }

    public void MoveTo(int line, int column, bool select)
    {
        Buffer.PushStackElement();
        Movement.MoveTo(Config, Buffer.Rope, Cursors, CursorPositions.Pos(line, column), select);
    }

    public void MoveLeft(bool select) => MoveCursors(MoveCommand.Left, select);

    public void MoveRight(bool select) => MoveCursors(MoveCommand.Right, select);

    public void MoveUp(bool select) => MoveCursors(MoveCommand.Up, select);

    public void MoveDown(bool select) => MoveCursors(MoveCommand.Down, select);

    public void MoveToBeginningOfLine(bool select) => MoveCursors(MoveCommand.Home, select);

    public void MoveToEndOfLine(bool select) => MoveCursors(MoveCommand.End, select);

    public void MoveToBeginningOfBuffer(bool select) => MoveCursors(MoveCommand.Top, select);

    public void MoveToEndOfBuffer(bool select) => MoveCursors(MoveCommand.Bottom, select);

    public void MoveWord(bool left, WordNavigationType nav, bool select)
    {
        Buffer.PushStackElement();
        Word.MoveWord(Config, Buffer.Rope, Cursors, left, nav, select);
    }

    public void SelectAll() => Movement.SelectAll(Buffer.Rope, Cursors);

    public void WordSelect(int line, int column, bool select)
    {
        Buffer.PushStackElement();
        Movement.SelectWord(Config, Buffer.Rope, Cursors, CursorPositions.Pos(line, column), select);
    }

    public void LineSelect(int line, int column, bool select)
    {
        Buffer.PushStackElement();
        Movement.SelectLine(Buffer.Rope, Cursors, CursorPositions.Pos(line, column), select);
    }

    public void AddCursorBelow()
    {
        Buffer.PushStackElement();
        Movement.AddCursorBelow(Config, Buffer.Rope, Cursors);
    }

    public void AddCursorAbove()
    {
        Buffer.PushStackElement();
        Movement.AddCursorAbove(Config, Buffer.Rope, Cursors);
    }

    // Editing

    public void Apply(EditOperation op)
    {
        if (op.PushStackElementBefore)
            Buffer.PushStackElement();
        var followUp = op.FollowUp;
        Cursors.TrackAutoClosed(Buffer.Rope, op.Edits, op.AutoClosed);

        if (op.Edits.Count > 0)
        {
            var rope = Buffer.Rope;
            var edits = op.Edits.Select(e => (
                new OffsetRange(rope.PositionToOffset(e.Range.Start), rope.PositionToOffset(e.Range.End)),
                e.Text)).ToList();
            var before = Selections.ToList();
            var previousTransaction = Buffer.LastTransactionId;
            Buffer.EditGrouped(edits, 0);
            var newTransaction = Buffer.LastTransactionId != previousTransaction;
            Buffer.SetLastTransactionMetadata(
                newTransaction ? before : null,
                op.SelectionsAfter.ToList()
            );
        }

        if (op.Edits.Count > 0 || op.Kind is EditOperationType.DeletingLeft or EditOperationType.DeletingRight)
            Prev = op.Kind;
        Cursors.SetSelections(op.SelectionsAfter);
        Cursors.Validate(Buffer.Rope);
        if (op.PushStackElementAfter)
            Buffer.PushStackElement();
        if (followUp is not null)
            Apply(followUp);
    }

    /// <summary>Monaco <c>viewModel.type(text, 'keyboard')</c>: one character (grapheme) at a time.</summary>
    public void TypeKeyboard(string text)
    {
        foreach (var g in Strings.Graphemes(text))
        {
            var grapheme = text.Substring(g.Start, g.Len);
            var op = WithLang(lang => LanguageTyping.TypeWithLanguage(Config, Buffer.Rope, Cursors, grapheme, Prev, lang));
            Apply(op);
        }
    }

    /// <summary>Monaco <c>viewModel.type(text)</c> from a non-keyboard source.</summary>
    public void TypeRaw(string text)
    {
        var op = Typing.TypeText(Config, Buffer.Rope, Cursors, text, Prev);
        Apply(op);
    }

    public void LineBreak() =>
        Apply(WithLang(lang => LanguageTyping.LineBreakWithLanguage(Config, Buffer.Rope, Cursors, lang)));

    public void DeleteLeft() =>
        Apply(WithLang(lang => LanguageTyping.DeleteLeftWithLanguage(Config, Buffer.Rope, Cursors, Prev, lang)));

    public void DeleteRight() => Apply(Typing.DeleteRight(Config, Buffer.Rope, Cursors, Prev));

    public void Tab() =>
        Apply(WithLang(lang => LanguageTyping.TabWithLanguage(Config, Buffer.Rope, Cursors, lang)));

    public void Outdent() => Apply(Typing.Outdent(Config, Buffer.Rope, Cursors));

    public void IndentLines() => Apply(NFMWorld.Reactor.CodeEditing.Lines.IndentLines(Config, Buffer.Rope, Cursors));

    public void Cut() => Apply(Typing.Cut(Config, Buffer.Rope, Cursors));

    public (string Text, bool FromEmptySelection, List<string> MultiCursorText) Copy() =>
        Typing.CopyText(Config, Buffer.Rope, Cursors);

    public void Paste(string text, bool pastedFromEmptySelection, IReadOnlyList<string>? multicursorText = null) =>
        Apply(Typing.Paste(Config, Buffer.Rope, Cursors, text, pastedFromEmptySelection, multicursorText));

    public void Run(Func<CursorConfig, Rope, CursorCollection, EditOperation> f) =>
        Apply(f(Config, Buffer.Rope, Cursors));

    /// <summary>Monaco <c>model.undo()</c>: reverts the last undo step and restores the selections from before it.</summary>
    public void Undo()
    {
        var outcome = Buffer.Undo();
        if (outcome?.Metadata is List<Selection> selections)
            Cursors.SetSelections(selections);
        Prev = null;
        Cursors.AutoClosedRanges.Clear();
        Cursors.Validate(Buffer.Rope);
    }

    public void Redo()
    {
        var outcome = Buffer.Redo();
        if (outcome?.Metadata is List<Selection> selections)
            Cursors.SetSelections(selections);
        Prev = null;
        Cursors.AutoClosedRanges.Clear();
        Cursors.Validate(Buffer.Rope);
    }
}
