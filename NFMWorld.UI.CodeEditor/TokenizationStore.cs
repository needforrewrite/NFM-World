using System.Diagnostics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Tokens of one line and the lexer state after it.</summary>
public sealed class TokenizedLine
{
    public TokenizedLine(IReadOnlyList<MonarchToken> tokens, MonarchState endState)
    {
        Tokens = tokens;
        EndState = endState;
    }

    public IReadOnlyList<MonarchToken> Tokens { get; }

    public MonarchState EndState { get; }
}

/// <summary>
/// Runs a Monarch grammar over a document line by line, keeping each line's tokens and end
/// state (Monaco's <c>TokenizationStateStore</c>). Edits mark the first changed line dirty;
/// tokenizing stops once a line's end state matches the state it had before the edit. Work is
/// lazy: <see cref="Advance"/> spends a time budget per frame and <see cref="EnsureRows"/> fills
/// the rows about to be painted.
/// </summary>
public sealed class TokenizationStore
{
    private sealed class LineEntry(MonarchToken[] tokens, MonarchState endState)
    {
        public MonarchToken[] Tokens { get; } = tokens;
        public MonarchState EndState { get; } = endState;
    }

    private readonly MonarchTokenizer _tokenizer;
    private List<LineEntry?> _lines = [];

    // Rows of the text before the last edit, for finding where tokenization converges.
    private List<LineEntry?>? _oldLines;
    private int _lastNewRow;
    private int _delta;
    private int _nextDirtyRow;
    private int _validCount;
    private Rope _rope = Rope.Empty;
    private int _version = -1;
    private int _retokenizedStart;
    private int _retokenizedEnd;

    public TokenizationStore(MonarchTokenizer tokenizer)
    {
        _tokenizer = tokenizer;
    }

    public MonarchTokenizer Tokenizer => _tokenizer;

    /// <summary>The version the tokenized text belongs to.</summary>
    public int Version => _version;

    /// <summary>Whether every row is tokenized.</summary>
    public bool IsFullyTokenized => _nextDirtyRow >= _lines.Count;

    /// <summary>Number of rows that currently have tokens.</summary>
    public int TokenizedRowCount => _validCount;

    /// <summary>First row of the range tokenized since the last edit (for tests and diagnostics).</summary>
    public int RetokenizedStart => _retokenizedStart;

    /// <summary>End (exclusive) of the range tokenized since the last edit.</summary>
    public int RetokenizedEnd => _retokenizedEnd;

    /// <summary>Forgets everything and schedules the whole document for tokenizing.</summary>
    public void Reset(Rope rope, int version)
    {
        _rope = rope;
        _version = version;
        _lines = new List<LineEntry?>(rope.LineCount);
        for (var i = 0; i < rope.LineCount; i++)
            _lines.Add(null);
        _oldLines = null;
        _nextDirtyRow = 0;
        _validCount = 0;
        _retokenizedStart = 0;
        _retokenizedEnd = 0;
    }

    /// <summary>
    /// Records an edit: rows from the first changed line (or the first untokenized line) on are
    /// tokenized again; the old lines are kept to stop at the first line whose state matches.
    /// </summary>
    public void ApplyEdits(Rope rope, Patch patch, Rope oldRope, int oldVersion, int newVersion)
    {
        _rope = rope;
        _version = newVersion;

        if (patch.IsEmpty)
        {
            return;
        }

        var firstRow = patch.Edits.Count > 0
            ? oldRope.OffsetToPosition(patch.Edits[0].Old.Start).Row
            : 0;
        firstRow = Math.Min(firstRow, _lines.Count);
        var dirtyStart = Math.Min(firstRow, _nextDirtyRow);
        // If a previous edit was still pending, its snapshot is no longer a valid target.
        var old = _lines;
        var newLineCount = rope.LineCount;
        var lastNewRow = rope.OffsetToPosition(patch.Edits[^1].New.End).Row;
        var lastOldRow = oldRope.OffsetToPosition(patch.Edits[^1].Old.End).Row;
        var lines = new List<LineEntry?>(newLineCount);
        for (var i = 0; i < newLineCount; i++)
            lines.Add(i < dirtyStart && i < old.Count ? old[i] : null);
        _validCount = Math.Min(dirtyStart, newLineCount);

        for (var i = 0; i < _validCount; i++)
        {
            if (lines[i] is null)
            {
                _validCount = i;

                break;
            }
        }

        _oldLines = old;
        _lastNewRow = lastNewRow;
        _delta = newLineCount - old.Count;
        _lines = lines;
        _nextDirtyRow = _validCount;
        _retokenizedStart = _nextDirtyRow;
        _retokenizedEnd = _nextDirtyRow;
    }

    /// <summary>Tokenizes at most <paramref name="maxRows"/> rows up to <paramref name="lastVisibleRow"/>.</summary>
    public void EnsureRows(int lastVisibleRow, int maxRows = 5000)
    {
        if (IsFullyTokenized || lastVisibleRow < 0)
            return;
        var target = Math.Min(lastVisibleRow, _lines.Count - 1);
        var done = 0;

        while (_nextDirtyRow <= target && done < maxRows)
        {
            if (!TokenizeOne())
                break;
            done++;
        }
    }

    /// <summary>Tokenizes rows until <paramref name="budget"/> is spent or the document is done.</summary>
    public bool Advance(TimeSpan budget)
    {
        if (IsFullyTokenized)
            return false;
        var start = Stopwatch.GetTimestamp();
        var budgetTicks = budget.TotalSeconds * Stopwatch.Frequency;
        var any = false;

        while (!IsFullyTokenized)
        {
            if (!TokenizeOne())
                break;
            any = true;

            if (Stopwatch.GetTimestamp() - start >= budgetTicks)
                break;
        }

        return any;
    }

    private bool TokenizeOne()
    {
        if (_nextDirtyRow >= _lines.Count)
            return false;
        var row = _nextDirtyRow;
        var state = row == 0
            ? _tokenizer.InitialState
            : _lines[row - 1]?.EndState;

        if (state is null)
            return false;
        var line = _rope.Line(row);
        var result = _tokenizer.Tokenize(line, state, true, LanguageRegistry.Embedded);
        var entry = new LineEntry(result.Tokens as MonarchToken[] ?? result.Tokens.ToArray(), result.EndState);
        if (_lines[row] is null)
            _validCount++;
        _lines[row] = entry;
        _retokenizedEnd = Math.Max(_retokenizedEnd, row + 1);

        if (_oldLines is not null && row > _lastNewRow)
        {
            var oldRow = row - _delta;

            if ((uint)oldRow < (uint)_oldLines.Count
                && _oldLines[oldRow] is { } oldEntry
                && oldEntry.EndState.Equals(result.EndState))
            {
                var newTail = row + 1;
                var oldTail = oldRow + 1;
                var count = Math.Min(_oldLines.Count - oldTail, _lines.Count - newTail);
                var copied = 0;

                for (; copied < count; copied++)
                {
                    if (_oldLines[oldTail + copied] is not { } tailEntry)
                        break;
                    if (_lines[newTail + copied] is null)
                        _validCount++;
                    _lines[newTail + copied] = tailEntry;
                }

                _oldLines = null;
                _nextDirtyRow = newTail + copied;
            }
            else
            {
                _nextDirtyRow = row + 1;
            }
        }
        else
        {
            _nextDirtyRow = row + 1;
        }

        while (_nextDirtyRow < _lines.Count && _lines[_nextDirtyRow] is not null)
            _nextDirtyRow++;

        return true;
    }

    /// <summary>Tokens of <paramref name="row"/>, or null while the row has not been tokenized.</summary>
    public IReadOnlyList<MonarchToken>? TokensAt(int row)
    {
        if ((uint)row >= (uint)_lines.Count)
            return null;

        return _lines[row]?.Tokens;
    }

    /// <summary>State after <paramref name="row"/>, or null while the row has not been tokenized.</summary>
    public MonarchState? EndStateAt(int row)
    {
        if ((uint)row >= (uint)_lines.Count)
            return null;

        return _lines[row]?.EndState;
    }

    /// <summary>Tokens and state of <paramref name="row"/>, or null.</summary>
    public TokenizedLine? Line(int row)
    {
        if ((uint)row >= (uint)_lines.Count || _lines[row] is not { } entry)
            return null;

        return new TokenizedLine(entry.Tokens, entry.EndState);
    }

    /// <summary>The Monaco standard token type of the character at UTF-16 <paramref name="offset"/>.</summary>
    public StandardTokenType TokenTypeAt(Rope rope, int offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(rope.Length - 1, 0));

        if (rope.Length == 0)
            return StandardTokenType.Other;
        var position = rope.OffsetToPosition(offset);
        var tokens = TokensAt(position.Row);

        if (tokens is null || tokens.Count == 0)
            return StandardTokenType.Other;
        var type = "";

        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Start > position.Column)
                break;
            type = tokens[i].Type;
        }

        return Classify(type);
    }

    /// <summary>Monaco standard token type of a Monarch token type name.</summary>
    public static StandardTokenType Classify(string type)
    {
        if (type.Length == 0)
            return StandardTokenType.Other;
        if (type.StartsWith("comment", StringComparison.Ordinal))
            return StandardTokenType.Comment;
        if (type.Contains("regex", StringComparison.Ordinal)
            || type.Contains("regexp", StringComparison.Ordinal))
            return StandardTokenType.RegEx;
        if (type.StartsWith("string", StringComparison.Ordinal)
            || type.StartsWith("character", StringComparison.Ordinal))
            return StandardTokenType.String;

        return StandardTokenType.Other;
    }

    /// <summary>Offset ranges of strings and comments intersecting <paramref name="range"/>.</summary>
    public List<OffsetRange> StringAndCommentRanges(Rope rope, OffsetRange range)
    {
        var result = new List<OffsetRange>();
        var start = Math.Clamp(range.Start, 0, rope.Length);
        var end = Math.Clamp(range.End, 0, rope.Length);

        if (start >= end)
            return result;
        var firstRow = rope.OffsetToPosition(start).Row;
        var lastRow = rope.OffsetToPosition(end).Row;

        for (var row = firstRow; row <= lastRow; row++)
        {
            var tokens = TokensAt(row);

            if (tokens is null || tokens.Count == 0)
                continue;
            var line = rope.LineRange(row);
            var lineLen = line.Length;

            for (var i = 0; i < tokens.Count; i++)
            {
                var type = tokens[i].Type;

                if (Classify(type) == StandardTokenType.Other)
                    continue;
                var tokenStart = line.Start + Math.Min(Math.Max(tokens[i].Start, 0), lineLen);
                var next = i + 1 < tokens.Count ? tokens[i + 1].Start : lineLen;
                var tokenEnd = line.Start + Math.Min(Math.Max(next, 0), lineLen);
                var from = Math.Max(tokenStart, start);
                var to = Math.Min(tokenEnd, end);
                if (to > from)
                    result.Add(new OffsetRange(from, to));
            }
        }

        return result;
    }
}
