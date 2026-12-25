using Maxine.Extensions.Mathematics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Identifies a decoration returned by <see cref="DecorationSet.Delta"/>.</summary>
public readonly record struct DecorationId(ulong Value);

/// <summary>Underline drawn under the decorated text.</summary>
public readonly record struct DecorationUnderline(Color Color, bool Wavy);

/// <summary>Which part of the overview ruler a mark occupies.</summary>
public enum OverviewRulerLane
{
    Left,
    Center,
    Right,
    Full,
}

/// <summary>Text injected before or after the decorated range. It is rendered inline but is not part of the text.</summary>
public sealed record InjectedText(string Content, TokenStyle Style, Color? Background);

/// <summary>How a decorated range is drawn.</summary>
public sealed record DecorationOptions
{
    /// <summary>Background behind the range.</summary>
    public Color? Background { get; init; }

    /// <summary>1px border around the range on each line.</summary>
    public Color? Border { get; init; }

    /// <summary>An underline under the range (e.g. diagnostic squiggles).</summary>
    public DecorationUnderline? Underline { get; init; }

    /// <summary>Text color and font style for the range.</summary>
    public TokenStyle? Text { get; init; }

    /// <summary>Paint background/border across the whole line(s).</summary>
    public bool IsWholeLine { get; init; }

    /// <summary>A glyph shown in the glyph margin on the start row.</summary>
    public (string Text, Color Color)? Glyph { get; init; }

    /// <summary>Line number color on the decorated rows.</summary>
    public Color? LineNumberColor { get; init; }

    /// <summary>A colored bar in the line decorations gutter area.</summary>
    public Color? GutterBar { get; init; }

    /// <summary>A mark in the overview ruler at the start row.</summary>
    public (Color Color, OverviewRulerLane Lane)? OverviewRuler { get; init; }

    /// <summary>Text shown before the range start.</summary>
    public InjectedText? Before { get; init; }

    /// <summary>Text shown after the range end.</summary>
    public InjectedText? After { get; init; }

    /// <summary>Shown when hovering the range.</summary>
    public string? HoverMessage { get; init; }

    /// <summary>How the range grows when text is typed at its edges.</summary>
    public Stickiness Stickiness { get; init; }

    /// <summary>Higher paints on top.</summary>
    public int ZIndex { get; init; }
}

/// <summary>A decoration as stored in the model.</summary>
public sealed record Decoration(DecorationId Id, OffsetRange Range, DecorationOptions Options, object? Owner);

/// <summary>All decorations of a model, kept in offsets and moved through every edit.</summary>
public sealed class DecorationSet
{
    private readonly List<Decoration> _decorations = [];
    private ulong _nextId;
    private int _maxLen;
    private bool _sorted;

    public int Count => _decorations.Count;

    public bool IsEmpty => _decorations.Count == 0;

    /// <summary>Removes <paramref name="old"/> and adds <paramref name="added"/>, returning the new ids in order.</summary>
    public List<DecorationId> Delta(
        object? owner,
        IReadOnlyList<DecorationId> old,
        IEnumerable<(OffsetRange Range, DecorationOptions Options)> added
    )
    {
        if (old.Count > 0)
            _decorations.RemoveAll(decoration => old.Contains(decoration.Id));
        var ids = new List<DecorationId>();

        foreach (var (range, options) in added)
        {
            _nextId++;
            var id = new DecorationId(_nextId);
            var normalized = new OffsetRange(
                Math.Min(range.Start, range.End),
                Math.Max(range.Start, range.End)
            );
            _maxLen = Math.Max(_maxLen, normalized.Length);
            _decorations.Add(new Decoration(id, normalized, options, owner));
            ids.Add(id);
        }

        _sorted = false;

        return ids;
    }

    /// <summary>Removes every decoration.</summary>
    public void Clear()
    {
        _decorations.Clear();
        _maxLen = 0;
    }

    /// <summary>The decoration with <paramref name="id"/>, if it still exists.</summary>
    public Decoration? Get(DecorationId id)
    {
        foreach (var decoration in _decorations)
        {
            if (decoration.Id == id)
                return decoration;
        }

        return null;
    }

    private void EnsureSorted()
    {
        if (_sorted)
            return;
        _decorations.Sort((a, b) =>
            {
                var start = a.Range.Start.CompareTo(b.Range.Start);

                if (start != 0)
                    return start;
                var end = a.Range.End.CompareTo(b.Range.End);

                if (end != 0)
                    return end;

                return a.Id.Value.CompareTo(b.Id.Value);
            }
        );
        _sorted = true;
    }

    /// <summary>Moves every decoration through <paramref name="patch"/>, honoring stickiness.</summary>
    public void ApplyPatch(Patch patch)
    {
        if (patch.IsEmpty)
            return;
        var maxLen = 0;

        for (var i = 0; i < _decorations.Count; i++)
        {
            var decoration = _decorations[i];
            var (startBias, endBias) = decoration.Options.Stickiness.Biases();
            var start = patch.TransformOffset(decoration.Range.Start, startBias);
            var end = Math.Max(patch.TransformOffset(decoration.Range.End, endBias), start);
            _decorations[i] = decoration with { Range = new OffsetRange(start, end) };
            maxLen = Math.Max(maxLen, end - start);
        }

        _maxLen = maxLen;
        _sorted = false;
    }

    /// <summary>
    /// Decorations intersecting <paramref name="range"/> (including touching empty ones)
    /// visible to <paramref name="editor"/>, sorted by z-index then start.
    /// </summary>
    public List<Decoration> InRange(OffsetRange range, object? editor)
    {
        EnsureSorted();
        var from = Math.Max(0, range.Start - _maxLen);
        var first = PartitionPoint(_decorations, decoration => decoration.Range.Start >= from);
        var result = new List<Decoration>();

        for (var i = first; i < _decorations.Count; i++)
        {
            var decoration = _decorations[i];

            if (decoration.Range.Start > range.End)
                break;

            if (decoration.Range.End < range.Start)
                continue;
            if (decoration.Owner is not null && !ReferenceEquals(decoration.Owner, editor))
                continue;
            result.Add(decoration);
        }

        return result
            .OrderBy(decoration => decoration.Options.ZIndex)
            .ThenBy(decoration => decoration.Range.Start)
            .ToList();
    }

    /// <summary>All decorations visible to <paramref name="editor"/>.</summary>
    public List<Decoration> All(object? editor)
    {
        EnsureSorted();
        var result = new List<Decoration>();

        foreach (var decoration in _decorations)
        {
            if (decoration.Owner is null || ReferenceEquals(decoration.Owner, editor))
                result.Add(decoration);
        }

        return result;
    }

    private static int PartitionPoint(List<Decoration> decorations, Func<Decoration, bool> predicate)
    {
        int low = 0, high = decorations.Count;

        while (low < high)
        {
            var middle = (low + high) / 2;
            if (predicate(decorations[middle]))
                high = middle;
            else
                low = middle + 1;
        }

        return low;
    }
}
