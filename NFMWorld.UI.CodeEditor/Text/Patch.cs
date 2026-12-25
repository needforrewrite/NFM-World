using System.Diagnostics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>One replaced span: <paramref name="Old"/> in the previous version, <paramref name="New"/> in the next.</summary>
public readonly record struct Edit(OffsetRange Old, OffsetRange New)
{
    public int OldLength => Old.End - Old.Start;
    public int NewLength => New.End - New.Start;
    internal int Delta => NewLength - OldLength;
}

/// <summary>Sorted, non-overlapping, non-adjacent edits that turn one version of the text into another.</summary>
public sealed class Patch : IEquatable<Patch>
{
    public static Patch Empty { get; } = new(Array.Empty<Edit>());

    private readonly Edit[] _edits;

    /// <summary>The edits must be sorted, neither overlap nor touch, and have consistent new ranges.</summary>
    public Patch(IEnumerable<Edit> edits)
    {
        _edits = edits.ToArray();
        AssertDisjoint(_edits);
    }

    public IReadOnlyList<Edit> Edits => _edits;

    public bool IsEmpty => _edits.Length == 0;

    /// <summary>
    /// Maps an old offset to the new version. An offset at an insertion point, or inside or at the
    /// start of a replaced span, goes to the start of the new text with <see cref="Bias.Left"/> and to
    /// its end with <see cref="Bias.Right"/>. The end of a replaced span goes to the end of the new text.
    /// </summary>
    public int TransformOffset(int offset, Bias bias)
    {
        int low = 0, high = _edits.Length;

        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_edits[middle].Old.End < offset)
                low = middle + 1;
            else
                high = middle;
        }

        if (low < _edits.Length && _edits[low].Old.Start <= offset)
        {
            var edit = _edits[low];
            var atEnd = offset == edit.Old.End && edit.Old.Start < edit.Old.End;

            return atEnd || bias == Bias.Right ? edit.New.End : edit.New.Start;
        }

        // Unchanged text after the previous edit keeps its distance from that edit's end.
        return low == 0 ? offset : offset + _edits[low - 1].New.End - _edits[low - 1].Old.End;
    }

    /// <summary>The patch mapping the new version back to the old one.</summary>
    public Patch Invert() => new(_edits.Select(e => new Edit(e.New, e.Old)));

    /// <summary>The patch equivalent to applying this one and then <paramref name="next"/>.</summary>
    public Patch Compose(Patch next)
    {
        if (next.IsEmpty)
            return this;
        if (IsEmpty)
            return next;

        // Works in the middle version: this patch's new ranges and next's old ranges are merged into
        // groups of overlapping or touching spans, and each group becomes one edit.
        var a = _edits;
        var b = next._edits;
        var result = new List<Edit>();
        int ia = 0, ib = 0;
        // Net length change of all edits strictly before the current group.
        int deltaA = 0, deltaB = 0;

        while (ia < a.Length || ib < b.Length)
        {
            var takeA = ia < a.Length && (ib >= b.Length || a[ia].New.Start <= b[ib].Old.Start);
            var lo = takeA ? a[ia].New.Start : b[ib].Old.Start;
            var hi = lo;
            int aFirst = ia, bFirst = ib;
            int groupDeltaA = 0, groupDeltaB = 0;

            while (true)
            {
                if (ia < a.Length && a[ia].New.Start <= hi)
                {
                    hi = Math.Max(hi, a[ia].New.End);
                    groupDeltaA += a[ia].Delta;
                    ia++;

                    continue;
                }

                if (ib < b.Length && b[ib].Old.Start <= hi)
                {
                    hi = Math.Max(hi, b[ib].Old.End);
                    groupDeltaB += b[ib].Delta;
                    ib++;

                    continue;
                }

                break;
            }

            var oldStart = ia > aFirst && a[aFirst].New.Start == lo ? a[aFirst].Old.Start : lo - deltaA;
            var oldEnd = ia > aFirst && a[ia - 1].New.End == hi ? a[ia - 1].Old.End : hi - deltaA - groupDeltaA;
            var newStart = ib > bFirst && b[bFirst].Old.Start == lo ? b[bFirst].New.Start : lo + deltaB;
            var newEnd = ib > bFirst && b[ib - 1].Old.End == hi ? b[ib - 1].New.End : hi + deltaB + groupDeltaB;
            deltaA += groupDeltaA;
            deltaB += groupDeltaB;

            var edit = new Edit(new OffsetRange(oldStart, oldEnd), new OffsetRange(newStart, newEnd));

            // Groups can still touch in the first or last version (a deletion next to an insertion).
            if (result.Count > 0 && (result[^1].Old.End >= edit.Old.Start || result[^1].New.End >= edit.New.Start))
            {
                var last = result[^1];
                result[^1] = new Edit(
                    new OffsetRange(last.Old.Start, edit.Old.End),
                    new OffsetRange(last.New.Start, edit.New.End)
                );
            }
            else
            {
                result.Add(edit);
            }
        }

        result.RemoveAll(e => e.OldLength == 0 && e.NewLength == 0);

        return new Patch(result);
    }

    public bool Equals(Patch? other) => other is not null && _edits.AsSpan().SequenceEqual(other._edits);

    public override bool Equals(object? obj) => Equals(obj as Patch);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var edit in _edits)
            hash.Add(edit);

        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(", ", _edits);

    [Conditional("DEBUG")]
    private static void AssertDisjoint(Edit[] edits)
    {
        for (var i = 1; i < edits.Length; i++)
        {
            Debug.Assert(
                edits[i - 1].Old.End < edits[i].Old.Start && edits[i - 1].New.End < edits[i].New.Start,
                "edits must be sorted and disjoint"
            );
        }
    }
}
