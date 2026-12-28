using System.Globalization;
using System.Text;

namespace NFMWorldLibrary.Rad;

/// <summary>Converts between Wavefront <c>.obj</c> files and polygons. OBJ is Y up, the game is Y down.</summary>
public static class WavefrontObj
{
    private const float SmallestKept = 50;
    private const float LargestKept = 5000;
    private const float RescaledSize = 300;
    private static readonly Color3 DefaultColor = new(200, 200, 220);

    /// <summary>
    /// Builds <c>.rad</c> text with one polygon per face. A model far outside the size of a car is centred and scaled.
    /// </summary>
    /// <param name="readMaterialFile">Returns the text of a material file named by <c>mtllib</c>, or null.</param>
    public static string Import(string obj, Func<string, string?> readMaterialFile)
    {
        var vertices = new List<Vector3?>();
        var materials = new Dictionary<string, Color3>(StringComparer.Ordinal);
        var faces = new List<(Color3 Color, int[] Vertices)>();
        var color = DefaultColor;

        foreach (var (keyword, rest) in Statements(obj))
        {
            switch (keyword)
            {
                case "v":
                    // A bad line still counts, or every later face would point at the wrong vertices.
                    vertices.Add(ReadVector(rest));

                    break;
                case "f":
                    if (ReadFace(rest, vertices) is { } face)
                        faces.Add((color, face));

                    break;
                case "mtllib":
                    if (readMaterialFile(rest) is { } library)
                        ReadMaterials(library, materials);

                    break;
                case "usemtl":
                    color = materials.GetValueOrDefault(rest, DefaultColor);

                    break;
            }
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var index in faces.SelectMany(face => face.Vertices))
        {
            min = Vector3.Min(min, vertices[index]!.Value);
            max = Vector3.Max(max, vertices[index]!.Value);
        }

        var size = faces.Count == 0 ? Vector3.Zero : max - min;
        var extent = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        var centre = Vector3.Zero;
        var scale = 1f;

        if (extent > 0 && extent is < SmallestKept or > LargestKept)
        {
            centre = (min + max) / 2;
            scale = RescaledSize / extent;
        }

        var text = new StringBuilder("// Imported from an OBJ file\n\n");
        var written = 0;

        foreach (var (faceColor, indices) in faces)
        {
            var points = new List<(int X, int Y, int Z)>(indices.Length);

            foreach (var index in indices)
            {
                var vertex = (vertices[index]!.Value - centre) * scale;
                // Two flipped axes keep the winding.
                var point = (Round(vertex.X), Round(-vertex.Y), Round(-vertex.Z));
                if (points.Count == 0 || points[^1] != point)
                    points.Add(point);
            }

            if (points.Count > 1 && points[^1] == points[0])
                points.RemoveAt(points.Count - 1);

            if (points.Count < 3)
                continue;

            written++;
            text.Append(CultureInfo.InvariantCulture, $"<p>\nc({faceColor.R},{faceColor.G},{faceColor.B})\n");
            foreach (var (x, y, z) in points)
                text.Append(CultureInfo.InvariantCulture, $"p({x},{y},{z})\n");
            text.Append("</p>\n\n");
        }

        return written > 0 ? text.ToString() : throw new InvalidDataException("The OBJ file has no faces to import.");
    }

    public static (string Obj, string Mtl) Export(IReadOnlyList<Rad3dPoly> polys, string materialFileName)
    {
        var obj = new StringBuilder();
        var mtl = new StringBuilder();
        var materials = new HashSet<Color3>();
        var vertex = 1;
        Color3? current = null;
        obj.Append(CultureInfo.InvariantCulture, $"mtllib {materialFileName}\n");

        foreach (var poly in polys)
        {
            if (poly.Points.Length < 3)
                continue;

            var color = poly.Color;
            var name = string.Create(CultureInfo.InvariantCulture, $"c_{color.R}_{color.G}_{color.B}");
            if (materials.Add(color))
                mtl.Append(
                    CultureInfo.InvariantCulture,
                    $"newmtl {name}\nKd {color.R / 255f:F4} {color.G / 255f:F4} {color.B / 255f:F4}\n\n"
                );

            foreach (var point in poly.Points)
                obj.Append(CultureInfo.InvariantCulture, $"v {Clean(point.X)} {Clean(-point.Y)} {Clean(-point.Z)}\n");

            if (current != color)
            {
                obj.Append("usemtl ").Append(name).Append('\n');
                current = color;
            }

            obj.Append('f');
            foreach (var _ in poly.Points)
                obj.Append(CultureInfo.InvariantCulture, $" {vertex++}");
            obj.Append('\n');
        }

        return (obj.ToString(), mtl.ToString());

        // Negating zero would print "-0".
        static float Clean(float value) => value == 0 ? 0 : value;
    }

    private static int Round(float value) => (int)MathF.Round(value, MidpointRounding.AwayFromZero);

    private static IEnumerable<(string Keyword, string Value)> Statements(string text)
    {
        // A trailing backslash continues the line.
        foreach (var raw in text.ReplaceLineEndings("\n").Replace("\\\n", " ").Split('\n'))
        {
            var line = raw.Trim();
            var space = line.AsSpan().IndexOfAny(' ', '\t');

            if (space > 0)
                yield return (line[..space], line[space..].Trim());
        }
    }

    private static Vector3? ReadVector(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        return parts.Length >= 3
               && TryRead(parts[0], out var x)
               && TryRead(parts[1], out var y)
               && TryRead(parts[2], out var z)
            ? new Vector3(x, y, z)
            : null;
    }

    private static bool TryRead(string text, out float value)
        => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private static int[]? ReadFace(string text, List<Vector3?> vertices)
    {
        var corners = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var indices = new int[corners.Length];

        for (var i = 0; i < corners.Length; i++)
        {
            var slash = corners[i].IndexOf('/');
            var number = slash < 0 ? corners[i] : corners[i][..slash];

            if (!int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                return null;

            // Negative indices count back from the last vertex read.
            index = index < 0 ? vertices.Count + index : index - 1;

            if (index < 0 || index >= vertices.Count || vertices[index] is null)
                return null;
            indices[i] = index;
        }

        return indices;
    }

    private static void ReadMaterials(string library, Dictionary<string, Color3> materials)
    {
        string? name = null;

        foreach (var (keyword, rest) in Statements(library))
        {
            if (keyword == "newmtl")
                name = rest;
            else if (keyword == "Kd" && name is not null && ReadVector(rest) is { } color)
                materials[name] = new Color3(Channel(color.X), Channel(color.Y), Channel(color.Z));
        }

        static short Channel(float value) => (short)Math.Clamp(Round(value * 255), 0, 255);
    }
}
