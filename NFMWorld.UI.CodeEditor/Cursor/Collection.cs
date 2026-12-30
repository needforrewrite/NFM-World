namespace NFMWorld.Reactor.CodeEditing;

/// <summary>How the selection was started, which decides how extending it behaves.</summary>
public enum SelectionStartKind
{
    /// <summary>A plain position or selection; extending moves only the head.</summary>
    Simple,
    /// <summary>Started by selecting a word; extending keeps that word selected and snaps to word boundaries.</summary>
    Word,
    /// <summary>Started by selecting a line; extending keeps that line selected and snaps to whole lines.</summary>
    Line,
}

/// <summary>The state of one cursor (Monaco <c>SingleCursorState</c>).</summary>
public sealed record SingleCursorState
{
    /// <summary>The range the selection was started from; empty for a <see cref="SelectionStartKind.Simple"/> start.</summary>
    public TextRange SelectionStart { get; init; }

    public SelectionStartKind SelectionStartKind { get; init; }

    /// <summary>Leftover visible columns of the selection start, used when it moves vertically.</summary>
    public int SelectionStartLeftoverVisibleColumns { get; init; }

    /// <summary>The cursor position (the selection's head).</summary>
    public TextPosition Position { get; init; }

    /// <summary>Leftover visible columns of <see cref="Position"/>.</summary>
    public int LeftoverVisibleColumns { get; init; }

    /// <summary>A collapsed cursor at <paramref name="p"/> with no leftover columns.</summary>
    public static SingleCursorState FromPosition(TextPosition p) => new()
    {
        SelectionStart = new TextRange(p, p),
        SelectionStartKind = SelectionStartKind.Simple,
        Position = p,
    };

    /// <summary>Monaco <c>CursorState.fromModelSelection</c>.</summary>
    public static SingleCursorState FromSelection(Selection s) => new()
    {
        SelectionStart = new TextRange(s.Anchor, s.Anchor),
        SelectionStartKind = SelectionStartKind.Simple,
        Position = s.Head,
    };

    /// <summary>Monaco <c>SingleCursorState._computeSelection</c>.</summary>
    public Selection Selection
    {
        get
        {
            var start = SelectionStart;

            if (start.Start == start.End || Position > start.Start)
                return new Selection(start.Start, Position);

            return new Selection(start.End, Position);
        }
    }

    /// <summary>True if the selection or the selection start is non-empty.</summary>
    public bool HasSelection =>
        !Selection.IsEmpty || SelectionStart.Start != SelectionStart.End;

    /// <summary>Monaco <c>SingleCursorState.move</c>.</summary>
    public SingleCursorState MoveTo(bool inSelectionMode, TextPosition p, int leftoverVisibleColumns) =>
        inSelectionMode
            ? this with { Position = p, LeftoverVisibleColumns = leftoverVisibleColumns }
            : new SingleCursorState
            {
                SelectionStart = new TextRange(p, p),
                SelectionStartKind = SelectionStartKind.Simple,
                SelectionStartLeftoverVisibleColumns = leftoverVisibleColumns,
                Position = p,
                LeftoverVisibleColumns = leftoverVisibleColumns,
            };

    /// <summary>Monaco <c>Cursor._setState</c> model-state validation.</summary>
    internal SingleCursorState Validated(ICursorModel model)
    {
        var selectionStart = CursorModelHelpers.ValidateRange(model, SelectionStart);
        var startLeftover = selectionStart == SelectionStart ? SelectionStartLeftoverVisibleColumns : 0;
        var position = CursorModelHelpers.ValidatePosition(model, Position);
        var leftover = position == Position ? LeftoverVisibleColumns : 0;

        return new SingleCursorState
        {
            SelectionStart = selectionStart,
            SelectionStartKind = SelectionStartKind,
            SelectionStartLeftoverVisibleColumns = startLeftover,
            Position = position,
            LeftoverVisibleColumns = leftover,
        };
    }
}

/// <summary>All cursors of an editor (Monaco <c>CursorCollection</c>). The first state is the primary cursor.</summary>
public sealed class CursorCollection
{
    private List<SingleCursorState> _states;
    private int _lastAddedCursorIndex;
    private ColumnSelectData? _columnSelectData;
    private readonly AutoClosedRanges _autoClosed = new();

    public CursorCollection() : this(SingleCursorState.FromPosition(TextPosition.Zero))
    {
    }

    /// <summary>A collection holding just <paramref name="state"/> as the primary cursor.</summary>
    public CursorCollection(SingleCursorState state)
    {
        _states = [state];
        _lastAddedCursorIndex = 0;
    }

    /// <summary>The primary cursor.</summary>
    public SingleCursorState Primary => _states[0];

    /// <summary>All cursors, primary first.</summary>
    public IReadOnlyList<SingleCursorState> All => _states;

    /// <summary>The selection of every cursor, primary first.</summary>
    public IReadOnlyList<Selection> Selections => _states.Select(s => s.Selection).ToList();

    /// <summary>Index of the most recently added secondary cursor, or 0.</summary>
    public int LastAddedCursorIndex => _states.Count == 1 ? 0 : _lastAddedCursorIndex;

    /// <summary>Replaces all cursor states (the first becomes primary), then merges overlapping cursors.</summary>
    public void SetStates(IReadOnlyList<SingleCursorState> states)
    {
        if (states.Count == 0)
            return;
        _columnSelectData = null;
        var oldLen = _states.Count;
        var newLen = states.Count;

        if (newLen > oldLen)
        {
            _lastAddedCursorIndex = newLen - 1;
        }
        else
        {
            for (var i = newLen; i < oldLen; i++)
            {
                var removeIndex = _states.Count - 2;
                RemoveSecondaryCursorBookkeeping(removeIndex);
                _states.RemoveAt(_states.Count - 1);
            }
        }

        _states = states.ToList();
        Normalize();
        ValidateAutoClosed();
    }

    /// <summary>Like <see cref="SetStates"/> with plain selections.</summary>
    public void SetSelections(IReadOnlyList<Selection> selections) =>
        SetStates(selections.Select(SingleCursorState.FromSelection).ToList());

    /// <summary>The ongoing column selection, if any.</summary>
    public ColumnSelectData? ColumnSelectData => _columnSelectData;

    internal void SetColumnSelectData(ColumnSelectData? data) => _columnSelectData = data;

    /// <summary>Removes all secondary cursors.</summary>
    public void KillSecondaryCursors()
    {
        if (_states.Count > 1)
        {
            _states.RemoveRange(1, _states.Count - 1);
        }

        _lastAddedCursorIndex = 0;
        ValidateAutoClosed();
    }

    /// <summary>The closing characters the editor auto-inserted.</summary>
    public AutoClosedRanges AutoClosedRanges => _autoClosed;

    /// <summary>Keeps <see cref="AutoClosedRanges"/> in sync with an edit operation.</summary>
    public void TrackAutoClosed(
        ICursorModel modelBefore,
        IReadOnlyList<(TextRange Range, string Text)> edits,
        IReadOnlyList<AutoClosedPair> autoClosed
    )
    {
        _autoClosed.Transform(modelBefore, edits);
        _autoClosed.Push(autoClosed);
    }

    private void ValidateAutoClosed()
    {
        if (!_autoClosed.IsEmpty)
            _autoClosed.Validate(Selections);
    }

    /// <summary>Clamps every cursor into <paramref name="model"/> and merges cursors that now overlap.</summary>
    public void Validate(ICursorModel model)
    {
        for (var i = 0; i < _states.Count; i++)
            _states[i] = _states[i].Validated(model);
        Normalize();
        ValidateAutoClosed();
    }

    internal void ValidatedStates(ICursorModel model, IReadOnlyList<SingleCursorState> states) =>
        SetStates(states.Select(s => s.Validated(model)).ToList());

    private void RemoveSecondaryCursorBookkeeping(int removeIndex)
    {
        if (_lastAddedCursorIndex > removeIndex)
            _lastAddedCursorIndex--;
    }

    private sealed class SortedState
    {
        public int Index { get; set; }
        public Selection Selection { get; set; }
    }

    /// <summary>Monaco <c>CursorCollection.normalize</c>.</summary>
    private void Normalize()
    {
        if (_states.Count == 1)
            return;
        var sorted = _states.Select((s, index) => new SortedState { Index = index, Selection = s.Selection })
            .OrderBy(s => s.Selection.Start)
            .ThenBy(s => s.Selection.End)
            .ToList();

        var i = 0;

        while (i + 1 < sorted.Count)
        {
            var current = sorted[i].Selection;
            var next = sorted[i + 1].Selection;
            var shouldMerge = next.IsEmpty || current.IsEmpty
                ? next.Start <= current.End
                : next.Start < current.End;

            if (!shouldMerge)
            {
                i++;

                continue;
            }

            var (winnerSorted, loserSorted) = sorted[i].Index < sorted[i + 1].Index ? (i, i + 1) : (i + 1, i);
            var loserIndex = sorted[loserSorted].Index;
            var winnerIndex = sorted[winnerSorted].Index;
            var loserSelection = sorted[loserSorted].Selection;
            var winnerSelection = sorted[winnerSorted].Selection;

            if (loserSelection != winnerSelection)
            {
                var start = loserSelection.Start < winnerSelection.Start ? loserSelection.Start : winnerSelection.Start;
                var end = loserSelection.End > winnerSelection.End ? loserSelection.End : winnerSelection.End;
                var loserLtr = loserSelection.Anchor == loserSelection.Start;
                var winnerLtr = winnerSelection.Anchor == winnerSelection.Start;
                bool ltr;

                if (loserIndex == _lastAddedCursorIndex)
                {
                    _lastAddedCursorIndex = winnerIndex;
                    ltr = loserLtr;
                }
                else
                {
                    ltr = winnerLtr;
                }

                var resulting = ltr ? new Selection(start, end) : new Selection(end, start);
                sorted[winnerSorted].Selection = resulting;
                _states[winnerIndex] = SingleCursorState.FromSelection(resulting);
            }

            foreach (var s in sorted)
            {
                if (s.Index > loserIndex)
                    s.Index--;
            }

            sorted.RemoveAt(loserSorted);
            RemoveSecondaryCursorBookkeeping(loserIndex - 1);
            _states.RemoveAt(loserIndex);
            // Stay at `i`: re-examine the merged cursor against its new neighbour.
        }
    }
}
