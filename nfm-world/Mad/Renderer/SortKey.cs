using System.Runtime.CompilerServices;

namespace NFMWorld;

public enum RenderBucket : byte
{
    Sky,
    Ground,
    GroundPolys,
    Mountains,

    StagePieces,

    StageHazard,

    SkidMarks,
    Flames,
    Dust,
    Chips,
    Sparks,
    FixHoopElectricity,

    FixFlare,

    Cars,

    CarTrail,
    WreckEffect,
    Water,
    WaterRipples,
    WreckSmoke,
    Weather,

    CheckpointBounds,

    CollisionDebugMesh
}

/// <summary>
/// Sort key for ordering draws within a <see cref="RenderQueue"/>.
/// Packs a <see cref="RenderBucket"/> (2 bits) and a sort value (30 bits) into a single uint.
/// </summary>
public readonly struct SortKey(uint value) : IEquatable<SortKey>, IComparable<SortKey>
{
    // Within the buckets meshes use. Faces are fully opaque; outlines have soft edges.
    public const ushort Faces = 0;
    public const ushort Outlines = 1;
    public const ushort Translucent = 2;

    // Within GroundPolys, after the polys. The plane is only here when it is flat.
    public const ushort GroundPlane = 1;
    public const ushort Clouds = 2;
    public readonly uint Value = value;

    public RenderBucket Bucket => (RenderBucket)(Value >> 16);
    public ushort SortValue => (ushort)(Value & 0xFFFF);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SortKey Create(RenderBucket bucket, ushort sortValue = 0)
    {
        return new SortKey(((uint)bucket << 16) | ((uint)sortValue & 0xFFFF));
    }

    public int CompareTo(SortKey other) => Value.CompareTo(other.Value);

    /// <summary>
    /// Orders terrain and ground before the sky, and ground polys after solid faces. What comes first marks its
    /// pixels in the stencil buffer, and later draws skip those.
    /// </summary>
    public static int CompareGroundLast(SortKey a, SortKey b)
    {
        var order = GroundLastOrder(a).CompareTo(GroundLastOrder(b));

        return order != 0 ? order : a.CompareTo(b);
    }

    private static int GroundLastOrder(SortKey key) => (key.Bucket, key.SortValue) switch
    {
        // Terrain writes depth first so buried faces are rejected before they can mark stencil.
        (RenderBucket.Ground, _) => 0,
        (RenderBucket.GroundPolys, Clouds) => 1,
        (RenderBucket.Mountains, _) => 2,
        (RenderBucket.StagePieces or RenderBucket.Cars, Faces) => 3,
        (RenderBucket.GroundPolys, _) => 4,
        // After the ground, so covered sky pixels are never shaded, but before the translucent faces and outlines
        // that blend against it.
        (RenderBucket.Sky, _) => 5,
        _ => 6
    };

    public static bool operator <(SortKey a, SortKey b) => a.Value < b.Value;
    public static bool operator >(SortKey a, SortKey b) => a.Value > b.Value;
    public static bool operator <=(SortKey a, SortKey b) => a.Value <= b.Value;
    public static bool operator >=(SortKey a, SortKey b) => a.Value >= b.Value;

    public bool Equals(SortKey other) => Value == other.Value;
    public override bool Equals(object? obj) => obj is SortKey other && Equals(other);
    public override int GetHashCode() => (int)Value;

    public static bool operator ==(SortKey left, SortKey right) => left.Equals(right);
    public static bool operator !=(SortKey left, SortKey right) => !left.Equals(right);
}
