using System.Text.Json.Serialization;
using TightPack;
using NFMWorld.PluginSystem;

namespace NFMWorldLibrary.Rad;

// init properties aren't compatible with CircularReference, so can't use record
[TightPackable(GenerateType.CircularReference), PluginVisible]
[method: PluginVisible]
public sealed partial class Rad3d(
    Color3[] colors,
    CarStats stats,
    Rad3dWheelDef[] wheels,
    Rad3dRimsDef? rims,
    Rad3dBoxDef[] boxes,
    Rad3dPoly[] polys,
    bool castsShadow,
    Vector2[] atp,
    string fileName = "hogan rewish",
    Rad3dCollisionMesh? collisionMesh = null,
    Rad3dCollisionHull? collisionHull = null,
    Rad3dAttachmentLine[]? atLines = null,
    CarStats? rechargedStats = null
)
{
    // Derived from Polys on read: Deserialization builds this type through the parameterless
    // constructor and assigns Polys afterwards, so a value captured in the constructor keeps
    // the empty array's radius and every deserialized model gets a zero-radius bounding
    // sphere (frustum culling then clips it as soon as its origin leaves the view).
    // Keyed on the array reference, so damage that mutates polys in place does not invalidate
    // it - the radius change is negligible, and Mesh copies the value when it is built.
    private Rad3dPoly[]? _maxRadiusPolys;
    private int _maxRadius;

    /// <summary>Set on a skinned car so its polygons do not change the size the physics sees.</summary>
    [TightPackIgnore]
    internal int? CollisionRadius { get; set; }

    [TightPackIgnore, PluginVisible]
    public int MaxRadius
    {
        get
        {
            if (CollisionRadius is { } radius)
                return radius;

            if (!ReferenceEquals(_maxRadiusPolys, Polys))
            {
                _maxRadiusPolys = Polys;
                _maxRadius = CalculateMaxRadius(Polys);
            }

            return _maxRadius;
        }
    }

    [JsonPropertyName("colors"), TightPackOrder(0), PluginVisible, NoGameplayEffect]
    public IReadOnlyList<Color3> Colors { get; set; } = colors;

    [JsonPropertyName("stats"), TightPackOrder(1), PluginVisible, AffectsGameplay]
    public CarStats Stats { get; set; } = stats;

    /// <summary>The car's second stat set (the <c>stats()</c> directive), or null if it had none.</summary>
    [JsonPropertyName("rechargedStats"), TightPackOrder(12), PluginVisible, AffectsGameplay]
    public CarStats? RechargedStats { get; set; } = rechargedStats;

    [JsonPropertyName("wheels"), TightPackOrder(2), PluginVisible, AffectsGameplay]
    public Rad3dWheelDef[] Wheels { get; set; } = wheels;

    [JsonIgnore, TightPackIgnore, NoGameplayEffect]
    public Rad3dWheelDef[]? SkinWheels { get; internal set; }

    [JsonIgnore, TightPackIgnore, NoGameplayEffect]
    public Rad3dWheelDef[] RenderWheels => SkinWheels ?? Wheels;

    [JsonPropertyName("rims"), TightPackOrder(3), PluginVisible, NoGameplayEffect]
    public Rad3dRimsDef? Rims { get; set; } = rims;

    [JsonPropertyName("boxes"), TightPackOrder(4), PluginVisible, AffectsGameplay]
    public Rad3dBoxDef[] Boxes { get; set; } = boxes;

    [JsonPropertyName("polys"), TightPackOrder(5), PluginVisible, NoGameplayEffect]
    public Rad3dPoly[] Polys { get; set; } = polys;

    [JsonPropertyName("shadow"), TightPackOrder(6), PluginVisible, NoGameplayEffect]
    public bool CastsShadow { get; set; } = castsShadow;

    [JsonPropertyName("atp"), TightPackOrder(7), PluginVisible, NoGameplayEffect]
    public Vector2[] Atp { get; set; } = atp;

    [JsonPropertyName("fileName"), TightPackOrder(8), PluginVisible, NoGameplayEffect]
    public string FileName { get; set; } = fileName;

    [JsonIgnore, TightPackIgnore, NoGameplayEffect]
    public string? ArchivePieceName { get; internal set; }

    [JsonPropertyName("collisionMesh"), TightPackOrder(9), PluginVisible, AffectsGameplay]
    public Rad3dCollisionMesh? CollisionMesh { get; set; } = collisionMesh;

    [JsonPropertyName("collisionHull"), TightPackOrder(10), PluginVisible, AffectsGameplay]
    public Rad3dCollisionHull? CollisionHull { get; set; } = collisionHull;

    [JsonPropertyName("atLines"), TightPackOrder(11), PluginVisible, NoGameplayEffect]
    public IReadOnlyList<Rad3dAttachmentLine>? AtLines { get; set; } = atLines;

    private readonly int _hashCode = CalculateHashCode(
        colors,
        stats,
        wheels,
        rims,
        boxes,
        polys,
        castsShadow,
        atp,
        collisionMesh,
        collisionHull,
        atLines
    );

    private readonly int _visualHashCode = CalculateVisualHashCode(colors, wheels, rims, polys, castsShadow);

    internal static int CalculateMaxRadius(Rad3dPoly[] polys)
    {
        var maxR = 0;

        foreach (var poly in polys)

        foreach (var point in poly.Points)
        {
            var rad = (int)float.Sqrt(point.X * point.X + point.Y * point.Y + point.Z * point.Z);

            if (rad > maxR)
            {
                maxR = rad;
            }
        }

        return maxR;
    }

    [TightPackConstructor]
    private Rad3d() : this([], default, [], null, [], [], false, [])
    {
    }

    [PluginVisible]
    public bool Equals(Rad3d? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        if (!Colors.SequenceEqual(other.Colors))
            return false;
        if (!Stats.Equals(other.Stats))
            return false;
        if (!Wheels.SequenceEqual(other.Wheels))
            return false;
        if (!Nullable.Equals(Rims, other.Rims))
            return false;
        if (!Boxes.SequenceEqual(other.Boxes))
            return false;
        if (!Polys.SequenceEqual(other.Polys))
            return false;
        if (CastsShadow != other.CastsShadow)
            return false;
        if (!Atp.SequenceEqual(other.Atp))
            return false;
        if (CollisionMesh != null && !CollisionMesh.Equals(other.CollisionMesh))
            return false;
        if (CollisionMesh == null && other.CollisionMesh != null)
            return false;
        if (CollisionHull != null && !CollisionHull.Equals(other.CollisionHull))
            return false;
        if (CollisionHull == null && other.CollisionHull != null)
            return false;
        if (AtLines != null && !AtLines.SequenceEqual(other.AtLines))
            return false;
        if (AtLines == null && other.AtLines != null)
            return false;

        return true;
    }

    private static int CalculateHashCode(
        Color3[] colors,
        CarStats stats,
        Rad3dWheelDef[] wheels,
        Rad3dRimsDef? rims,
        Rad3dBoxDef[] boxes,
        Rad3dPoly[] polys,
        bool castsShadow,
        Vector2[] atp,
        Rad3dCollisionMesh? colMesh,
        Rad3dCollisionHull? colHull,
        Rad3dAttachmentLine[]? atLines
    )
    {
        var hashCode = new HashCode();
        hashCode.Add(colors.Length);

        foreach (var color in colors)
        {
            hashCode.Add(color);
        }

        hashCode.Add(stats);
        hashCode.Add(wheels.Length);

        foreach (var wheel in wheels)
        {
            hashCode.Add(wheel);
        }

        hashCode.Add(rims);
        hashCode.Add(boxes.Length);

        foreach (var box in boxes)
        {
            hashCode.Add(box);
        }

        hashCode.Add(polys.Length);

        foreach (var poly in polys)
        {
            hashCode.Add(poly);
        }

        hashCode.Add(castsShadow);
        hashCode.Add(atp.Length);

        foreach (var at in atp)
        {
            hashCode.Add(at);
        }

        if (colMesh != null)
        {
            hashCode.Add(colMesh);
        }

        if (colHull != null)
        {
            hashCode.Add(colHull);
        }

        if (atLines != null)
        {
            hashCode.Add(atLines.Length);

            foreach (var atLine in atLines)
            {
                hashCode.Add(atLine);
            }
        }

        return hashCode.ToHashCode();
    }

    private static int CalculateVisualHashCode(
        Color3[] colors,
        Rad3dWheelDef[] wheels,
        Rad3dRimsDef? rims,
        Rad3dPoly[] polys,
        bool castsShadow
    )
    {
        var hashCode = new HashCode();
        hashCode.Add(colors.Length);

        foreach (var color in colors)
        {
            hashCode.Add(color);
        }

        hashCode.Add(wheels.Length);

        foreach (var wheel in wheels)
        {
            hashCode.Add(wheel);
        }

        hashCode.Add(rims);
        hashCode.Add(polys.Length);

        foreach (var poly in polys)
        {
            hashCode.Add(poly);
        }

        hashCode.Add(castsShadow);

        return hashCode.ToHashCode();
    }

    [PluginVisible]
    public override int GetHashCode()
    {
        return _hashCode;
    }

    [PluginVisible]
    public Rad3d(Rad3dPoly[] polys, bool castsShadow, string fileName) : this(
        [],
        new CarStats(),
        [],
        null,
        [],
        polys,
        castsShadow,
        [],
        fileName
    )
    {
    }

    [PluginVisible]
    public class VisualEqualityComparer : IEqualityComparer<Rad3d>
    {
        [PluginVisible] public static VisualEqualityComparer Instance { get; } = new();

        [PluginVisible]
        public bool Equals(Rad3d? x, Rad3d? y)
        {
            if (x is null && y is null)
                return true;
            if (x is null || y is null)
                return false;
            if (!x.Colors.SequenceEqual(y.Colors))
                return false;
            if (!x.Wheels.SequenceEqual(y.Wheels))
                return false;
            if (!Nullable.Equals(x.Rims, y.Rims))
                return false;
            if (!x.Polys.SequenceEqual(y.Polys))
                return false;

            for (var i = 0; i < x.Polys.Length; i++)
                if (x.Polys[i].Shade != y.Polys[i].Shade)
                    return false;

            if (x.CastsShadow != y.CastsShadow)
                return false;

            return true;
        }

        [PluginVisible]
        public int GetHashCode(Rad3d obj)
        {
            return obj._visualHashCode;
        }
    }
}
