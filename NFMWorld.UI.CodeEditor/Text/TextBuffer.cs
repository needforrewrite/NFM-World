using System.Diagnostics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Identifies one undo step. Ids increase in creation order.</summary>
public readonly record struct TransactionId(long Value) : IComparable<TransactionId>
{
    public int CompareTo(TransactionId other) => Value.CompareTo(other.Value);
}

/// <summary>Two edits in a batch overlap; nothing was applied.</summary>
public sealed class OverlappingRangesException(OffsetRange first, OffsetRange second)
    : ArgumentException($"overlapping edit ranges {first} and {second}")
{
    /// <summary>The earlier range, after clipping and merging touching ranges.</summary>
    public OffsetRange First { get; } = first;

    public OffsetRange Second { get; } = second;
}

/// <summary>
/// A position that follows the text as it is edited. <see cref="Bias"/> decides what happens when
/// text is inserted exactly there; an anchor inside deleted text collapses to the deletion point.
/// Resolving costs <c>O(edits since creation)</c>, so long-lived holders should
/// <see cref="TextBuffer.Refresh"/> them.
/// </summary>
public readonly record struct Anchor
{
    internal Anchor(int offset, Bias bias, int version)
    {
        Offset = offset;
        Bias = bias;
        Version = version;
    }

    internal int Offset { get; }
    internal int Version { get; }

    public Bias Bias { get; }

    /// <summary>The start of the text, whatever is inserted there.</summary>
    public static Anchor Min => default;

    /// <summary>The end of the text, whatever is appended.</summary>
    public static Anchor Max => new(int.MaxValue, Bias.Right, 0);
}

public readonly record struct AnchorRange(Anchor Start, Anchor End);

/// <summary>How a tracked range behaves when text is typed at its edges.</summary>
public enum Stickiness
{
    AlwaysGrowsWhenTypingAtEdges,
    NeverGrowsWhenTypingAtEdges,
    GrowsOnlyWhenTypingBefore,
    GrowsOnlyWhenTypingAfter,
}

public static class StickinessExtensions
{
    /// <summary>Biases for the start and end anchors of a range.</summary>
    public static (Bias Start, Bias End) Biases(this Stickiness stickiness) => stickiness switch
    {
        Stickiness.NeverGrowsWhenTypingAtEdges => (Bias.Right, Bias.Left),
        Stickiness.GrowsOnlyWhenTypingBefore => (Bias.Left, Bias.Left),
        Stickiness.GrowsOnlyWhenTypingAfter => (Bias.Right, Bias.Right),
        _ => (Bias.Left, Bias.Right),
    };
}

/// <summary>An immutable view of a buffer at one version.</summary>
public sealed record BufferSnapshot(Rope Rope, int Version, LineEnding LineEnding);

/// <summary>Result of <see cref="TextBuffer.Undo"/> or <see cref="TextBuffer.Redo"/>.</summary>
/// <param name="Patch">How the text changed, from the version before the call to the current one.</param>
/// <param name="Metadata">The transaction's <c>before</c> state for undo, <c>after</c> for redo.</param>
public sealed record UndoOutcome(TransactionId TransactionId, Patch Patch, object? Metadata);

/// <summary>
/// A versioned text buffer with batched edits, anchors and operation-based undo/redo. Text is stored
/// with <c>\n</c> line breaks; offsets index that normalized text.
/// </summary>
public sealed class TextBuffer
{
    private readonly record struct RecordedEdit(OffsetRange OldRange, OffsetRange NewRange, string OldText, string NewText);

    private sealed class Transaction(TransactionId id, long? group, object? before)
    {
        public TransactionId Id { get; } = id;
        public long? Group { get; } = group;

        /// <summary>Each batch was applied atomically; batches were applied in order.</summary>
        public List<RecordedEdit[]> Batches { get; } = [];

        public bool Sealed;
        public object? Before = before;
        public object? After;
    }

    // _patches[v] transforms version v into version v + 1.
    private readonly List<Patch> _patches = [];
    private readonly List<Transaction> _undo = [];
    private readonly List<Transaction> _redo = [];
    private Transaction? _open;
    private int _openDepth;
    private long _nextId;

    /// <summary>
    /// Creates a buffer from file contents: strips a BOM, detects the line ending
    /// (<paramref name="defaultLineEnding"/> when there are no line breaks) and normalizes to <c>\n</c>.
    /// </summary>
    public TextBuffer(string text = "", LineEnding defaultLineEnding = LineEnding.Lf)
    {
        if (text.StartsWith('\uFEFF'))
        {
            text = text[1..];
            HasBom = true;
        }

        LineEnding = LineEndings.Detect(text, defaultLineEnding);
        Rope = new Rope(LineEndings.Normalize(text));
    }

    /// <summary>The current text, with <c>\n</c> line breaks.</summary>
    public Rope Rope { get; private set; }

    /// <summary>Bumped once per applied batch, including each batch an undo or redo replays.</summary>
    public int Version => _patches.Count;

    public int Length => Rope.Length;

    /// <summary>Used by <see cref="Text"/>. Changing it is not an undoable edit and moves no offsets.</summary>
    public LineEnding LineEnding { get; set; }

    /// <summary>Whether the original text started with a BOM.</summary>
    public bool HasBom { get; }

    public BufferSnapshot Snapshot() => new(Rope, Version, LineEnding);

    /// <summary>The text with the buffer's line ending and without a BOM.</summary>
    public string Text()
    {
        var text = Rope.ToString();

        return LineEnding == LineEnding.Crlf ? text.Replace("\n", "\r\n") : text;
    }

    /// <summary><see cref="Text"/> with the BOM restored, for saving.</summary>
    public string FileText() => HasBom ? "\uFEFF" + Text() : Text();

    /// <summary>
    /// Applies the edits atomically as one undo step (or as part of the open transaction). Ranges
    /// refer to the current text, are clamped and clipped to whole characters, may come in any order
    /// but must not overlap; touching ranges are merged. Inserted line breaks are normalized.
    /// </summary>
    /// <exception cref="OverlappingRangesException"/>
    public Patch Edit(IEnumerable<(OffsetRange Range, string Text)> edits) => EditInternal(edits, null);

    /// <summary>
    /// Like <see cref="Edit"/>, but merged into the previous undo step if that used the same
    /// <paramref name="group"/> and no <see cref="PushStackElement"/> happened since.
    /// </summary>
    public Patch EditGrouped(IEnumerable<(OffsetRange Range, string Text)> edits, long group) => EditInternal(edits, group);

    private Patch EditInternal(IEnumerable<(OffsetRange Range, string Text)> edits, long? group)
    {
        var normalized = NormalizeEdits(edits);

        if (normalized.Count == 0)
            return Patch.Empty;
        var recorded = new RecordedEdit[normalized.Count];
        var patch = Apply(normalized, recorded);
        Record(recorded, group);

        return patch;
    }

    private List<(OffsetRange Range, string Text)> NormalizeEdits(IEnumerable<(OffsetRange Range, string Text)> edits)
    {
        var sorted = edits
            .Select(e => (
                Range: new OffsetRange(
                    Rope.ClipOffset(Math.Min(e.Range.Start, e.Range.End), Bias.Left),
                    Rope.ClipOffset(Math.Max(e.Range.Start, e.Range.End), Bias.Right)
                ),
                Text: LineEndings.Normalize(e.Text)))
            .OrderBy(e => e.Range.Start)
            .ThenBy(e => e.Range.End);

        var merged = new List<(OffsetRange Range, string Text)>();

        foreach (var (range, text) in sorted)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];

                if (last.Range.End > range.Start)
                    throw new OverlappingRangesException(last.Range, range);

                if (last.Range.End == range.Start)
                {
                    merged[^1] = (new OffsetRange(last.Range.Start, range.End), last.Text + text);

                    continue;
                }
            }

            merged.Add((range, text));
        }

        merged.RemoveAll(e => e.Range.IsEmpty && e.Text.Length == 0);

        return merged;
    }

    /// <summary>Applies normalized edits without touching undo history.</summary>
    private Patch Apply(IReadOnlyList<(OffsetRange Range, string Text)> edits, RecordedEdit[]? recorded)
    {
        var old = Rope;
        var result = Rope.Empty;
        var patchEdits = new Edit[edits.Count];
        var previousEnd = 0;

        for (var i = 0; i < edits.Count; i++)
        {
            var (range, text) = edits[i];
            result = result.Append(old.Slice(new OffsetRange(previousEnd, range.Start)));
            var newRange = new OffsetRange(result.Length, result.Length + text.Length);
            result = result.Append(text);
            if (recorded is not null)
                recorded[i] = new RecordedEdit(range, newRange, old.TextForRange(range), text);
            patchEdits[i] = new Edit(range, newRange);
            previousEnd = range.End;
        }

        Rope = result.Append(old.Slice(new OffsetRange(previousEnd, old.Length)));
        var patch = new Patch(patchEdits);
        _patches.Add(patch);

        return patch;
    }

    private void Record(RecordedEdit[] batch, long? group)
    {
        _redo.Clear();

        if (_open is not null)
        {
            _open.Batches.Add(batch);

            return;
        }

        var last = _undo.Count > 0 ? _undo[^1] : null;

        if (group is not null && last is { Sealed: false } && last.Group == group)
        {
            last.Batches.Add(batch);

            return;
        }

        if (last is not null)
            last.Sealed = true;
        var transaction = new Transaction(new TransactionId(++_nextId), group, null) { Sealed = group is null };
        transaction.Batches.Add(batch);
        _undo.Add(transaction);
    }

    /// <summary>Every edit until the matching <see cref="EndTransaction"/> becomes one undo step. Nests.</summary>
    public void StartTransaction(object? before = null)
    {
        if (_openDepth == 0)
            _open = new Transaction(new TransactionId(++_nextId), null, before);
        _openDepth++;
    }

    /// <summary>Returns the id when the outermost transaction closes and contains edits.</summary>
    public TransactionId? EndTransaction(object? after = null)
    {
        Debug.Assert(_openDepth > 0, "EndTransaction without StartTransaction");
        _openDepth = Math.Max(_openDepth - 1, 0);

        if (_openDepth > 0 || _open is null)
            return null;

        var transaction = _open;
        _open = null;

        if (transaction.Batches.Count == 0)
            return null;
        transaction.After = after;
        transaction.Sealed = true;
        PushStackElement();
        _undo.Add(transaction);

        return transaction.Id;
    }

    /// <summary>Prevents the next grouped edit from merging into the current undo step.</summary>
    public void PushStackElement()
    {
        if (_undo.Count > 0)
            _undo[^1].Sealed = true;
    }

    /// <summary>
    /// Sets the state saved with the most recent undo step. <paramref name="before"/> is only recorded
    /// if the step has none yet; a non-null <paramref name="after"/> always replaces.
    /// </summary>
    public void SetLastTransactionMetadata(object? before, object? after)
    {
        if (_undo.Count == 0)
            return;
        var last = _undo[^1];
        last.Before ??= before;
        if (after is not null)
            last.After = after;
    }

    /// <summary>Drops undo and redo history. Versions and patches are kept so anchors stay valid.</summary>
    public void ClearHistory()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public TransactionId? LastTransactionId => _undo.Count > 0 ? _undo[^1].Id : null;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public UndoOutcome? Undo()
    {
        Debug.Assert(_open is null, "Undo inside a transaction");

        if (_undo.Count == 0)
            return null;
        var transaction = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        var patch = Patch.Empty;

        for (var i = transaction.Batches.Count - 1; i >= 0; i--)
        {
            var inverse = Array.ConvertAll(transaction.Batches[i], e => (e.NewRange, e.OldText));
            patch = patch.Compose(Apply(inverse, null));
        }

        transaction.Sealed = true;
        _redo.Add(transaction);

        return new UndoOutcome(transaction.Id, patch, transaction.Before);
    }

    public UndoOutcome? Redo()
    {
        if (_redo.Count == 0)
            return null;
        var transaction = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);

        var patch = Patch.Empty;

        foreach (var batch in transaction.Batches)
        {
            var forward = Array.ConvertAll(batch, e => (e.OldRange, e.NewText));
            patch = patch.Compose(Apply(forward, null));
        }

        _undo.Add(transaction);

        return new UndoOutcome(transaction.Id, patch, transaction.After);
    }

    /// <summary>All changes since <paramref name="version"/>, as one patch.</summary>
    public Patch EditsSince(int version)
    {
        var patch = Patch.Empty;
        for (var i = Math.Max(version, 0); i < _patches.Count; i++)
            patch = patch.Compose(_patches[i]);

        return patch;
    }

    public Anchor AnchorAt(int offset, Bias bias) => new(Rope.ClipOffset(offset, bias), bias, Version);

    /// <summary>Stays before text inserted at it.</summary>
    public Anchor AnchorBefore(int offset) => AnchorAt(offset, Bias.Left);

    /// <summary>Moves after text inserted at it.</summary>
    public Anchor AnchorAfter(int offset) => AnchorAt(offset, Bias.Right);

    public AnchorRange AnchorRange(OffsetRange range, Stickiness stickiness)
    {
        var (start, end) = stickiness.Biases();

        return new AnchorRange(AnchorAt(range.Start, start), AnchorAt(range.End, end));
    }

    /// <summary>The current offset of <paramref name="anchor"/>.</summary>
    public int Resolve(Anchor anchor)
    {
        if (anchor.Offset == int.MaxValue)
            return Rope.Length;
        var offset = anchor.Offset;
        for (var i = anchor.Version; i < _patches.Count; i++)
            offset = _patches[i].TransformOffset(offset, anchor.Bias);

        return Math.Min(offset, Rope.Length);
    }

    /// <summary>The current range; collapses to the start if the ends crossed.</summary>
    public OffsetRange ResolveRange(AnchorRange range)
    {
        var start = Resolve(range.Start);

        return new OffsetRange(start, Math.Max(Resolve(range.End), start));
    }

    /// <summary>The same position re-based on the current version, so later resolution is cheap.</summary>
    public Anchor Refresh(Anchor anchor) =>
        anchor.Offset == int.MaxValue ? anchor : new Anchor(Resolve(anchor), anchor.Bias, Version);
}
