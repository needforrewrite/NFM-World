using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using HoleyDiver;
using TightPack;
using NFMWorld.PluginSystem;
using NFMWorld.Sentry;

namespace NFMWorldLibrary.Rad;

[TightPackable(GenerateType.CircularReference)]
[PluginVisible]
public readonly partial record struct Rad3dPoly
{
    /// <summary>
    /// Not a serialized field's value: the constant is written into <see cref="TriangulationVersion"/>,
    /// and the payload layout it describes changed with the TightPack wire format.
    /// </summary>
    public const int CurrentTriangulationVersion = 3;

    [JsonPropertyName("c"), TightPackOrder(0), PluginVisible]
    public Color3 Color { get; init; }

    [JsonPropertyName("colnum"), TightPackOrder(1), PluginVisible]
    public int? ColNum { get; init; }

    [JsonPropertyName("polyType"), TightPackOrder(2), PluginVisible]
    public PolyType PolyType { get; init; }

    [JsonPropertyName("lineType"), TightPackOrder(3), PluginVisible]
    public LineType? LineType { get; init; }

    [JsonPropertyName("decalOffset"), TightPackOrder(4)]
    public float DecalOffset { get; init; }

    /// <summary>
    /// Renders with the fake reflective sheen. RAD tag: <c>shiny</c> or
    /// <c>shiny(strength,brightness)</c> (values clamp to 0..4).
    /// </summary>
    [JsonPropertyName("shiny"), TightPackOrder(11), PluginVisible, NoGameplayEffect]
    public bool Shiny { get; init; }

    /// <summary>How strong the chrome blend is; 1 is the default, higher values are more mirror-like.</summary>
    [JsonPropertyName("shinyStrength"), TightPackOrder(12), PluginVisible, NoGameplayEffect]
    public float ShinyStrength { get; init; } = 1f;

    /// <summary>Multiplier on the poly's shaded colour before the chrome is blended in; 1 is unchanged.</summary>
    [JsonPropertyName("shinyBrightness"), TightPackOrder(13), PluginVisible, NoGameplayEffect]
    public float ShinyBrightness { get; init; } = 1f;

    [JsonPropertyName("p"), TightPackOrder(5)]
    public Vector3[] Points { get; init; }

    [JsonPropertyName("tri"), TightPackOrder(6)]
    public ImmutableArray<uint> Triangles { get; init; }

    [JsonPropertyName("cent"), TightPackOrder(7)]
    public Vector3 Centroid { get; init; }

    [JsonPropertyName("norm"), TightPackOrder(8)]
    public Vector3 Normal { get; init; }

    [JsonPropertyName("triVersion"), TightPackOrder(9)]
    public int TriangulationVersion { get; init; }

    [JsonPropertyName("triAlgorithm"), TightPackOrder(10)]
    public PolygonTriangulator.TriangulationAlgorithm TriangulationAlgorithm { get; init; } =
        PolygonTriangulator.TriangulationAlgorithm.Libtess;

    /// <summary>Set by the parser; not serialized, since packages are addressed by their hash.</summary>
    [JsonIgnore, TightPackIgnore]
    public PolyShade Shade { get; init; }

    /// <summary>A <c>detail()</c> polygon, which a stage can hide per piece. Not serialized, like <see cref="Shade"/>.</summary>
    [JsonIgnore, TightPackIgnore]
    public bool Detail { get; init; }

    /// <summary>The uncut polygon's <see cref="PolyShading.Edges"/>, for one that was cut into pieces.</summary>
    [JsonIgnore, TightPackIgnore]
    public (Vector3 First, Vector3 Second)? ShadeEdges { get; init; }

    private readonly int _hashCode;

    [TightPackConstructor]
    public Rad3dPoly() : this(default, null, default, null, 0, [])
    {
    }

    public Rad3dPoly(
        Color3 Color,
        int? ColNum,
        PolyType PolyType,
        LineType? LineType,
        float DecalOffset,
        Vector3[] Points,
        ImmutableArray<uint>? Triangles = null,
        Vector3? Centroid = null,
        Vector3? Normal = null,
        PolygonTriangulator.TriangulationAlgorithm TriangulationAlgorithm = PolygonTriangulator.TriangulationAlgorithm.Libtess,
        bool Shiny = false,
        float ShinyStrength = 1f,
        float ShinyBrightness = 1f
    )
    {
        this.Color = Color;
        this.ColNum = ColNum;
        this.PolyType = PolyType;
        this.LineType = LineType;
        this.DecalOffset = DecalOffset;
        this.Shiny = Shiny;
        this.ShinyStrength = ShinyStrength;
        this.ShinyBrightness = ShinyBrightness;
        this.Points = Points;
        this.Triangles = Triangles ?? Triangulate(Points);
        this.Centroid = Centroid ?? PolygonTriangulator.ComputeCentroid(Points);
        this.Normal = Normal ?? GetNormal(Points, this.Centroid);
        this.TriangulationAlgorithm = TriangulationAlgorithm;
        TriangulationVersion = Triangles != null ? int.MaxValue : CurrentTriangulationVersion; // Manual triangulation = max value
        _hashCode = CalculateHashCode(
            Color,
            ColNum,
            PolyType,
            LineType,
            DecalOffset,
            Shiny,
            ShinyStrength,
            ShinyBrightness,
            Points,
            this.Triangles.AsSpan()
        );
    }

    private static Vector3 GetNormal(Vector3[] verts, Vector3 centroid)
    {
        if (verts.Length < 3)
        {
            return new Vector3(0, 0, 1);
        }

        if (verts.Length == 3)
        {
            // Compute triangle normal
            var normal = Vector3.Normalize(
                Vector3.Cross(
                    verts[1] - verts[0],
                    verts[2] - verts[0]
                )
            );

            return normal;
        }

        return PolygonTriangulator.ComputeBestFitPlaneNormal(verts, centroid);
    }

    private ImmutableArray<uint> Triangulate(Vector3[] verts)
    {
        if (verts.Length <= 2)
        {
            return [];
        }

        if (verts.Length <= 3)
        {
            return [0, 1, 2];
        }

        var transaction = SentrySdk.StartTransaction($"TriangulatePoly_{TriangulationAlgorithm}", "rad3dpoly.triangulation");
        var arr = ImmutableCollectionsMarshal.AsImmutableArray(
            PolygonTriangulator.Triangulate(verts, TriangulationAlgorithm).Triangles
        );
        transaction.Finish();

        return arr;
    }

    public bool Equals(Rad3dPoly other)
    {
        if (!Color.Equals(other.Color))
            return false;
        if (ColNum != other.ColNum)
            return false;
        if (PolyType != other.PolyType)
            return false;
        if (LineType != other.LineType)
            return false;
        if (!DecalOffset.Equals(other.DecalOffset))
            return false;
        if (Shiny != other.Shiny)
            return false;
        if (!ShinyStrength.Equals(other.ShinyStrength))
            return false;
        if (!ShinyBrightness.Equals(other.ShinyBrightness))
            return false;

        return Points.SequenceEqual(other.Points);
    }

    private static int CalculateHashCode(
        Color3 color,
        int? colNum,
        PolyType polyType,
        LineType? lineType,
        float decalOffset,
        bool shiny,
        float shinyStrength,
        float shinyBrightness,
        ReadOnlySpan<Vector3> points,
        ReadOnlySpan<uint> triangles
    )
    {
        var hashCode = new HashCode();
        hashCode.Add(color);
        hashCode.Add(colNum);
        hashCode.Add(polyType);
        hashCode.Add(lineType);
        hashCode.Add(decalOffset);
        hashCode.Add(shiny);
        hashCode.Add(shinyStrength);
        hashCode.Add(shinyBrightness);
        hashCode.Add(points.Length);

        foreach (var point in points)
        {
            hashCode.Add(point);
        }

        hashCode.Add(triangles.Length);

        foreach (var triangle in triangles)
        {
            hashCode.Add(triangle);
        }

        return hashCode.ToHashCode();
    }

    public override int GetHashCode()
    {
        return _hashCode;
    }

    public Rad3dPoly WithPoints(Vector3[] verts, ImmutableArray<uint>? tris)
    {
        return this with
        {
            Points = verts,
            Triangles = tris ?? Triangulate(verts),
            Centroid = PolygonTriangulator.ComputeCentroid(verts),
            Normal = GetNormal(verts, PolygonTriangulator.ComputeCentroid(verts)),
            ShadeEdges = null
        };
    }

    public Rad3dPoly SafeClone()
    {
        return this with { Points = [.. Points] };
    }
}
