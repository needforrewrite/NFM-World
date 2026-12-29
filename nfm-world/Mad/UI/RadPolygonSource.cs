using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI;

/// <summary>
/// A spot where stage pieces snap together: a point, or a line along one axis, which has no position on that axis.
/// </summary>
internal readonly record struct RadAttachment(AttachmentLineDirection? Line, float X, float Z)
{
    internal Vector3 Position => new(X, 0, Z);

    internal static int Count(Rad3d model) => model.Atp.Length + (model.AtLines?.Count ?? 0);

    /// <summary>Counts the model's points first and then its lines. Null when the index is outside both.</summary>
    internal static RadAttachment? Get(Rad3d model, int index)
    {
        if (index < 0 || index >= Count(model))
            return null;
        if (index < model.Atp.Length)
            return new RadAttachment(null, model.Atp[index].X, model.Atp[index].Y);

        var (direction, offset) = model.AtLines![index - model.Atp.Length];

        return direction == AttachmentLineDirection.X
            ? new RadAttachment(direction, 0, (float)offset)
            : new RadAttachment(direction, (float)offset, 0);
    }

    internal bool CanMove(int axis) => axis switch
    {
        0 => Line != AttachmentLineDirection.X,
        2 => Line != AttachmentLineDirection.Z,
        _ => false
    };

    // Adding zero turns -0 into 0.
    internal static string Format(float value) => (value + 0f).ToString("0.####", CultureInfo.InvariantCulture);

    internal string ToSource() => Line switch
    {
        AttachmentLineDirection.X => $"atline(x,{Format(Z)})",
        AttachmentLineDirection.Z => $"atline(z,{Format(X)})",
        _ => $"atp({Format(X)},{Format(Z)})"
    };
}

/// <summary>
/// Finds and edits polygon, collision and attachment lines in <c>.rad</c> text, leaving the rest of the file alone. It reads
/// lines the way <see cref="RadParser"/> does, so block n is polygon n of the parsed model.
/// </summary>
internal static class RadPolygonSource
{
    /// <summary>The blocks of the model's own polygons. Wheel polygons are not part of that index.</summary>
    internal static List<(int Start, int End)> BodyBlocks(string text)
        => Blocks(text).Where(block => !block.Wheel).Select(block => (block.Start, block.End)).ToList();

    internal static List<(int Start, int End)> TrackBlocks(string text)
    {
        var blocks = new List<(int, int)>();
        var start = -1;

        foreach (var (at, end) in Lines(text))
        {
            var line = text.AsSpan(at, end - at);

            if (line.StartsWith("<track>"))
            {
                if (start >= 0)
                    blocks.Add((start, at));
                start = at;
            }
            else if (start >= 0 && line.StartsWith("</track>"))
            {
                blocks.Add((start, at + 8));
                start = -1;
            }
        }

        if (start >= 0)
            blocks.Add((start, text.Length));

        return blocks;
    }

    /// <summary>
    /// A polygon without a color takes the last one written before it, so every edit that moves, removes or
    /// recolors blocks first writes those colors out.
    /// </summary>
    internal static string WithExplicitColors(string text)
    {
        var newline = Newline(text);
        var color = "c(0,0,0)";
        StringBuilder? result = null;
        var copied = 0;

        foreach (var (start, end, _) in Blocks(text))
        {
            var own = false;

            foreach (var (at, lineEnd) in Lines(text, start, end))
            {
                var line = text.AsSpan(at, lineEnd - at);

                if (!line.StartsWith("c("))
                    continue;
                own = true;
                if (!line.StartsWith("c(g)"))
                    color = line[..(line.IndexOf(')') + 1)].ToString();
            }

            if (own)
                continue;

            var insert = text.IndexOf('\n', start) + 1;
            (result ??= new StringBuilder(text.Length)).Append(text, copied, insert - copied).Append(color).Append(newline);
            copied = insert;
        }

        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
    }

    internal static string Delete(string text, IReadOnlySet<int> polygons)
    {
        text = WithExplicitColors(text);
        var blocks = BodyBlocks(text);

        foreach (var index in polygons.Where(i => i < blocks.Count).OrderDescending())
        {
            var (start, end) = blocks[index];
            if (text.AsSpan(end).StartsWith("\r\n"))
                end += 2;
            else if (text.AsSpan(end).StartsWith("\n"))
                end++;
            text = text.Remove(start, end - start);
        }

        return text;
    }

    /// <summary>Adds mirrored copies behind the last selected block, and says which polygons they became.</summary>
    internal static (string Text, int First, int Count) Mirror(string text, IReadOnlySet<int> polygons, int axis)
    {
        text = WithExplicitColors(text);
        var blocks = BodyBlocks(text);
        var selected = polygons.Where(i => i < blocks.Count).Order().ToArray();

        if (selected.Length == 0)
            return (text, 0, 0);

        var newline = Newline(text);
        var copies = string.Concat(
            selected.Select(i => newline + newline + MirrorBlock(text[blocks[i].Start..blocks[i].End], axis))
        );

        return (text.Insert(blocks[selected[^1]].End, copies), selected[^1] + 1, selected.Length);
    }

    internal static string Recolor(string text, IReadOnlySet<int> polygons, Color3 color)
        => Rewrite(
            WithExplicitColors(text),
            polygons,
            block =>
            {
                foreach (var (at, end) in Lines(block))
                {
                    var line = block.AsSpan(at, end - at);

                    if (line.StartsWith("c("))
                        return $"{block.AsSpan(0, at)}c({color.R},{color.G},{color.B}){block.AsSpan(at + line.IndexOf(')') + 1)}";
                }

                return block;
            }
        );

    internal static string Rewrite(string text, IReadOnlySet<int> polygons, Func<string, string> edit)
    {
        var blocks = BodyBlocks(text);

        foreach (var index in polygons.Where(i => i < blocks.Count).OrderDescending())
        {
            var (start, end) = blocks[index];
            text = string.Concat(text.AsSpan(0, start), edit(text[start..end]), text.AsSpan(end));
        }

        return text;
    }

    /// <summary>Rewrites every <c>p(x,y,z)</c> line, keeping its indentation and whatever follows it.</summary>
    internal static string MapPoints(string text, Func<Int3, Int3> map)
    {
        StringBuilder? result = null;
        var copied = 0;

        foreach (var (at, end) in Lines(text))
        {
            if (!TryReadPoint(text.AsSpan(at, end - at), out var point, out var length))
                continue;
            var mapped = map(point);
            (result ??= new StringBuilder(text.Length)).Append(text, copied, at - copied)
                .Append(CultureInfo.InvariantCulture, $"p({mapped.X},{mapped.Y},{mapped.Z})");
            copied = at + length;
        }

        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
    }

    internal static List<Int3> Points(string text)
    {
        var points = new List<Int3>();
        foreach (var (at, end) in Lines(text))
            if (TryReadPoint(text.AsSpan(at, end - at), out var point, out _))
                points.Add(point);

        return points;
    }

    /// <summary>The value a collision box line sets, or 0 when the block has no such line.</summary>
    internal static int TrackValue(string text, int track, string name)
    {
        var (start, end) = TrackBlocks(text)[track];
        var value = 0;

        foreach (var (at, lineEnd) in Lines(text, start, end))
        {
            var line = text.AsSpan(at, lineEnd - at);
            if (IsCall(line, name)
                && int.TryParse(
                    line[(name.Length + 1)..line.IndexOf(')')],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var read
                ))
                value = read;
        }

        return value;
    }

    internal static string SetTrackValues(string text, int track, IReadOnlyDictionary<string, int> values)
    {
        var (start, end) = TrackBlocks(text)[track];
        var newline = Newline(text);
        var block = text[start..end];

        foreach (var (name, value) in values)
        {
            var call = string.Create(CultureInfo.InvariantCulture, $"{name}({value})");
            var written = false;

            foreach (var (at, lineEnd) in Lines(block).AsEnumerable().Reverse())
            {
                var line = block.AsSpan(at, lineEnd - at);

                if (!IsCall(line, name))
                    continue;
                block = $"{block.AsSpan(0, at)}{call}{block.AsSpan(at + line.IndexOf(')') + 1)}";
                written = true;
            }

            if (written)
                continue;

            var close = block.LastIndexOf("</track>", StringComparison.Ordinal);
            block = close < 0
                ? block.TrimEnd('\r', '\n') + newline + call + newline
                : block.Insert(close, call + newline);
        }

        return string.Concat(text.AsSpan(0, start), block, text.AsSpan(end));
    }

    /// <summary>
    /// The <c>atp</c> calls and then the <c>atline</c> calls, the order <see cref="RadAttachment.Get"/> counts in.
    /// </summary>
    internal static List<(int Start, int End)> AttachmentLines(string text)
    {
        var points = new List<(int, int)>();
        var lines = new List<(int, int)>();

        foreach (var (at, end) in Lines(text))
        {
            var line = text.AsSpan(at, end - at);
            if (IsCall(line, "atp"))
                points.Add((at, end));
            else if (IsCall(line, "atline"))
                lines.Add((at, end));
        }

        points.AddRange(lines);

        return points;
    }

    internal static string SetAttachment(string text, int index, RadAttachment attachment)
    {
        var (start, end) = AttachmentLines(text)[index];

        return $"{text.AsSpan(0, start)}{attachment.ToSource()}{text.AsSpan(text.IndexOf(')', start, end - start) + 1)}";
    }

    /// <summary>Adds an attachment behind every other one, or at the end of a file without any.</summary>
    internal static string AddAttachment(string text, RadAttachment attachment)
    {
        var newline = Newline(text);
        var existing = AttachmentLines(text);

        if (existing.Count > 0)
            return text.Insert(existing.Max(line => line.End), newline + attachment.ToSource());

        return text + (text.Length == 0 || text.EndsWith('\n') ? "" : newline) + attachment.ToSource() + newline;
    }

    internal static string DeleteAttachment(string text, int index)
    {
        var (start, end) = AttachmentLines(text)[index];
        start = text.LastIndexOf('\n', start) + 1;
        var next = text.IndexOf('\n', end);

        return text.Remove(start, (next < 0 ? text.Length : next + 1) - start);
    }

    private static string MirrorBlock(string block, int axis)
    {
        var points = Points(block);
        var copy = MapPoints(block, point => Flip(point, axis));

        foreach (var (at, end) in Lines(copy))
        {
            var line = copy.AsSpan(at, end - at);

            if (!line.StartsWith("decal"))
                continue;

            // The decal moves along the normal, whose sign follows the point order. Keep it on the outer side.
            var normal = Normal(points);
            var mirrored = Normal(points.ConvertAll(point => Flip(point, axis)));

            if (Vector3.Dot(Flip(normal, axis), mirrored) >= 0)
                return copy;

            var hasValue = line.StartsWith("decal(");
            var value = hasValue ? BracketParser.GetNumber<float>(line) : -1f;
            var length = hasValue ? line.IndexOf(')') + 1 : 5;

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{copy.AsSpan(0, at)}decal({-value:R}){copy.AsSpan(at + length)}"
            );
        }

        return copy;
    }

    private static Int3 Flip(Int3 point, int axis) => axis switch
    {
        0 => new Int3(-point.X, point.Y, point.Z),
        1 => new Int3(point.X, -point.Y, point.Z),
        _ => new Int3(point.X, point.Y, -point.Z)
    };

    private static Vector3 Flip(Vector3 vector, int axis) => axis switch
    {
        0 => vector with { X = -vector.X },
        1 => vector with { Y = -vector.Y },
        _ => vector with { Z = -vector.Z }
    };

    private static Vector3 Normal(List<Int3> points)
        => new Rad3dPoly().WithPoints(
            points.Select(point => new Vector3(point.X, point.Y, point.Z)).ToArray(),
            ImmutableArray<uint>.Empty
        ).Normal;

    private static bool TryReadPoint(ReadOnlySpan<char> line, out Int3 point, out int length)
    {
        point = default;
        length = line.IndexOf(')') + 1;

        if (!line.StartsWith("p(") || length == 0)
            return false;

        Span<Range> parts = stackalloc Range[4];
        var arguments = line[2..(length - 1)];

        if (arguments.Split(parts, ',') != 3
            || !TryReadInt(arguments[parts[0]], out var x)
            || !TryReadInt(arguments[parts[1]], out var y)
            || !TryReadInt(arguments[parts[2]], out var z))
            return false;

        point = new Int3(x, y, z);

        return true;
    }

    private static bool TryReadInt(ReadOnlySpan<char> text, out int value)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool IsCall(ReadOnlySpan<char> line, string name)
        => line.StartsWith(name) && line.Length > name.Length && line[name.Length] == '(' && line.Contains(')');

    private static string Newline(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static List<(int Start, int End, bool Wheel)> Blocks(string text)
    {
        var blocks = new List<(int, int, bool)>();
        var start = -1;
        var wheel = false;
        var inWheel = false;

        foreach (var (at, end) in Lines(text))
        {
            var line = text.AsSpan(at, end - at);

            if (line.StartsWith("<wheel"))
                inWheel = true;
            else if (line.StartsWith("</wheel>"))
                inWheel = false;
            else if (line.StartsWith("<p>") || line.StartsWith("[p]"))
                (start, wheel) = (at, inWheel);
            else if (start >= 0 && line.StartsWith("wheel"))
                wheel = true;
            else if (start >= 0 && (line.StartsWith("</p>") || line.StartsWith("[/p]")))
            {
                blocks.Add((start, at + 4, wheel));
                start = -1;
            }
        }

        return blocks;
    }

    /// <summary>Every line between two offsets, trimmed of surrounding white space.</summary>
    private static List<(int Start, int End)> Lines(string text, int from = 0, int to = -1)
    {
        var lines = new List<(int, int)>();
        if (to < 0)
            to = text.Length;

        while (from < to)
        {
            var next = text.IndexOf('\n', from, to - from);
            var end = next < 0 ? to : next;
            var at = from;
            from = end + 1;
            while (at < end && char.IsWhiteSpace(text[at]))
                at++;
            while (end > at && char.IsWhiteSpace(text[end - 1]))
                end--;
            if (end > at)
                lines.Add((at, end));
        }

        return lines;
    }
}
