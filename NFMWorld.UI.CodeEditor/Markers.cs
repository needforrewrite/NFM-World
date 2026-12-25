using Maxine.Extensions.Mathematics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Marker severity; picks the color and whether it is marked in the overview ruler.</summary>
public enum MarkerSeverity
{
    /// <summary>A hint; no squiggle, only a hover message.</summary>
    Hint,
    /// <summary>Information: blue squiggle.</summary>
    Info,
    /// <summary>A warning: yellow squiggle and overview ruler mark.</summary>
    Warning,
    /// <summary>An error: red squiggle and overview ruler mark.</summary>
    Error,
}

public static class MarkerSeverityExtensions
{
    /// <summary>Monaco's default error/warning/info/hint foreground colors.</summary>
    public static Color Color(this MarkerSeverity severity) => severity switch
    {
        MarkerSeverity.Error => new Color(0xf1, 0x4c, 0x4c),
        MarkerSeverity.Warning => new Color(0xcc, 0xa7, 0x00),
        MarkerSeverity.Info => new Color(0x37, 0x94, 0xff),
        _ => new Color(0xee, 0xee, 0xee),
    };
}

/// <summary>A diagnostic marker.</summary>
public sealed record Marker
{
    /// <summary>How serious it is.</summary>
    public required MarkerSeverity Severity { get; init; }

    /// <summary>The message, shown on hover and by marker navigation.</summary>
    public required string Message { get; init; }

    /// <summary>
    /// The range (0-based rows, UTF-16 columns). An empty range is widened to one character.
    /// </summary>
    public required TextRange Range { get; init; }

    /// <summary>E.g. <c>rustc</c>; shown after the message.</summary>
    public string? Source { get; init; }

    /// <summary>E.g. a lint name; shown after the message with the source.</summary>
    public string? Code { get; init; }

    /// <summary>The message with the source and code appended.</summary>
    public string HoverText()
    {
        var text = Message;
        if (Source is not null && Code is not null)
            text += $" `{Source}({Code})`";
        else if (Source is not null)
            text += $" `{Source}`";
        else if (Code is not null)
            text += $" `({Code})`";

        return text;
    }
}

/// <summary>Markers of one model, by owner (e.g. one per linter), and their decorations.</summary>
public sealed class MarkerSet
{
    private readonly Dictionary<string, (List<Marker> Markers, List<DecorationId> Ids)> _byOwner = new(StringComparer.Ordinal);

    /// <summary>
    /// Replaces the markers of <paramref name="owner"/> and their decorations in
    /// <paramref name="decorations"/>. Returns the decoration ids created.
    /// </summary>
    public List<DecorationId> SetMarkers(
        Rope rope,
        DecorationSet decorations,
        string owner,
        IReadOnlyList<Marker> markers
    )
    {
        var old = _byOwner.Remove(owner, out var previous) ? previous.Ids : [];
        var added = markers.Select(marker => ToDecoration(rope, marker));
        var ids = decorations.Delta(null, old, added);
        if (markers.Count > 0)
            _byOwner[owner] = (markers.ToList(), ids);

        return ids;
    }

    /// <summary>All markers with their current ranges (they move with edits), sorted by position.</summary>
    public List<Marker> Markers(Rope rope, DecorationSet decorations)
    {
        var all = new List<Marker>();

        foreach (var (markers, ids) in _byOwner.Values)
        {
            var count = Math.Min(markers.Count, ids.Count);

            for (var i = 0; i < count; i++)
            {
                var marker = markers[i];

                if (decorations.Get(ids[i]) is { } decoration)
                {
                    marker = marker with
                    {
                        Range = new TextRange(
                            rope.OffsetToPosition(decoration.Range.Start),
                            rope.OffsetToPosition(decoration.Range.End)
                        ),
                    };
                }

                all.Add(marker);
            }
        }

        all.Sort((a, b) =>
            {
                var position = a.Range.Start.CompareTo(b.Range.Start);

                if (position != 0)
                    return position;

                return ((int)b.Severity).CompareTo((int)a.Severity);
            }
        );

        return all;
    }

    private static (OffsetRange Range, DecorationOptions Options) ToDecoration(Rope rope, Marker marker)
    {
        var start = rope.PositionToOffset(rope.ClipPosition(marker.Range.Start, Bias.Left));
        var end = rope.PositionToOffset(rope.ClipPosition(marker.Range.End, Bias.Right));
        // Monaco widens empty markers to the word or character there.
        if (end <= start)
            end = Math.Min(rope.ClipOffset(start + 1, Bias.Right), rope.Length);
        var color = marker.Severity.Color();
        var options = new DecorationOptions
        {
            Underline = marker.Severity != MarkerSeverity.Hint
                ? new DecorationUnderline(color, true)
                : null,
            OverviewRuler = marker.Severity >= MarkerSeverity.Warning
                ? (color, OverviewRulerLane.Right)
                : null,
            HoverMessage = marker.HoverText(),
            Stickiness = Stickiness.NeverGrowsWhenTypingAtEdges,
            ZIndex = 10 + (int)marker.Severity,
        };

        return (new OffsetRange(start, end), options);
    }
}
