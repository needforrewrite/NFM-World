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

    /// <summary>Seconds the blink outline is lit; zero disables blinking.</summary>
    [JsonPropertyName("blinkOn"), TightPackOrder(14), PluginVisible, NoGameplayEffect]
    public float BlinkOn { get; init; }

    /// <summary>Seconds the blink outline is dark.</summary>
    [JsonPropertyName("blinkOff"), TightPackOrder(15), PluginVisible, NoGameplayEffect]
    public float BlinkOff { get; init; }

    /// <summary>Offset into the blink cycle, in seconds.</summary>
    [JsonPropertyName("blinkPhase"), TightPackOrder(16), PluginVisible, NoGameplayEffect]
    public float BlinkPhase { get; init; }

    /// <summary>Seconds a second lit pulse lasts, after <see cref="BlinkOn"/> and <see cref="BlinkOff"/>; zero is off.</summary>
    [JsonPropertyName("blinkOn2"), TightPackOrder(17), PluginVisible, NoGameplayEffect]
    public float BlinkOn2 { get; init; }

    /// <summary>Seconds of darkness after the second lit pulse.</summary>
    [JsonPropertyName("blinkOff2"), TightPackOrder(18), PluginVisible, NoGameplayEffect]
    public float BlinkOff2 { get; init; }

    [JsonIgnore, TightPackIgnore] public bool Blink => BlinkOn > 0f;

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
        float ShinyBrightness = 1f,
        float BlinkOn = 0f,
        float BlinkOff = 0f,
        float BlinkPhase = 0f,
        float BlinkOn2 = 0f,
        float BlinkOff2 = 0f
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
        this.BlinkOn = BlinkOn;
        this.BlinkOff = BlinkOff;
        this.BlinkPhase = BlinkPhase;
        this.BlinkOn2 = BlinkOn2;
        this.BlinkOff2 = BlinkOff2;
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
            BlinkOn,
            BlinkOff,
            BlinkPhase,
            BlinkOn2,
            BlinkOff2,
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
        if (!BlinkOn.Equals(other.BlinkOn))
            return false;
        if (!BlinkOff.Equals(other.BlinkOff))
            return false;
        if (!BlinkPhase.Equals(other.BlinkPhase))
            return false;
        if (!BlinkOn2.Equals(other.BlinkOn2))
            return false;
        if (!BlinkOff2.Equals(other.BlinkOff2))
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
        float blinkOn,
        float blinkOff,
        float blinkPhase,
        float blinkOn2,
        float blinkOff2,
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
        hashCode.Add(blinkOn);
        hashCode.Add(blinkOff);
        hashCode.Add(blinkPhase);
        hashCode.Add(blinkOn2);
        hashCode.Add(blinkOff2);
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
