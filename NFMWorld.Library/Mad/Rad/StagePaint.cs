using System.Text.Json.Serialization;
using TightPack;

namespace NFMWorldLibrary.Rad;

public sealed partial class Rad3d
{
    [JsonIgnore, TightPackIgnore] public Rad3d? PaintSource { get; private set; }
    [JsonIgnore, TightPackIgnore] public string? StagePaint { get; private set; }

    public IEnumerable<Color3> PaintColors()
    {
        var source = PaintSource ?? this;

        return source.Polys.Select(p => p.Color).Concat(source.Boxes.Select(b => b.Color)).Distinct();
    }

    public static string EncodePaint(IReadOnlyDictionary<Color3, Color3> colors)
    {
        static string Hex(Color3 c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

        return string.Join(
            ".",
            colors.Where(p => p.Key != p.Value)
                .Select(p => Hex(p.Key) + Hex(p.Value)).Order(StringComparer.Ordinal)
        );
    }

    public static Dictionary<Color3, Color3> DecodePaint(string? text)
    {
        Dictionary<Color3, Color3> colors = [];

        if (string.IsNullOrEmpty(text))
            return colors;

        foreach (var pair in text.Split('.'))
        {
            if (pair.Length != 12)
                throw new FormatException("Expected two six-digit RGB colors.");
            var rgb = Convert.FromHexString(pair);
            colors[new(rgb[0], rgb[1], rgb[2])] = new(rgb[3], rgb[4], rgb[5]);
        }

        return colors;
    }

    public Rad3d WithStagePaint(string? text)
    {
        var source = PaintSource ?? this;

        if (string.IsNullOrEmpty(text))
            return source;
        var colors = DecodePaint(text);
        var polys = source.Polys.Select(p => colors.TryGetValue(p.Color, out var color)
            ? new Rad3dPoly(
                color,
                p.ColNum,
                p.PolyType == PolyType.Flat ? PolyType.PaintedFlat : p.PolyType,
                p.LineType,
                p.DecalOffset,
                p.Points,
                p.Triangles,
                p.Centroid,
                p.Normal,
                p.TriangulationAlgorithm,
                p.Shiny,
                p.ShinyStrength,
                p.ShinyBrightness
            ) { TriangulationVersion = p.TriangulationVersion, Shade = p.Shade }
            : p).ToArray();
        var boxes = source.Boxes.Select(b => b with { Color = colors.GetValueOrDefault(b.Color, b.Color) }).ToArray();

        return new Rad3d(
            source.Colors.ToArray(),
            source.Stats,
            source.Wheels,
            source.Rims,
            boxes,
            polys,
            source.CastsShadow,
            source.Atp,
            source.FileName,
            source.CollisionMesh,
            source.CollisionHull,
            source.AtLines?.ToArray(),
            source.RechargedStats
        )
        {
            ArchivePieceName = source.ArchivePieceName,
            PaintSource = source,
            StagePaint = text
        };
    }
}
