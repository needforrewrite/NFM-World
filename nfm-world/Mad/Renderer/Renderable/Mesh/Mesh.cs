using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Maxine.Extensions.Mathematics;
using NFMWorld.Shaders;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld;

/// <summary>
/// How a mesh should be drawn outside the normal opaque pass - an editor-only concept, set per
/// mesh via <see cref="Mesh.OverlayMode"/>. The depth/blend state this used to be applied with
/// (XNA's per-draw <c>BlendState</c>/<c>DepthStencilState</c> save-set-restore) is baked into
/// pipelines in the new model, so the choice is now "which pipeline", not "which state".
/// </summary>
public enum PolyOverlayMode
{
    /// <summary>Normal opaque draw - the game's own pipeline.</summary>
    None,

    /// <summary>Translucent, depth-tested but not depth-written (highlight quads, wheel overlays).</summary>
    DepthRead,

    /// <summary>Translucent with depth testing and writing off (the reference-car ghost, drawn after a depth clear).</summary>
    NoDepth,
}

public class Mesh : IDisposable
{
    public IReadOnlyList<Rad3dPoly> OriginalPolys;
    public Rad3dPoly[] Polys;

    protected Submesh?[] Submeshes;
    protected LineMesh?[]? LineMeshes;

    public int GroundAt;

    public string FileName;
    public Mesh? ClonedMesh;

    public int MaxRadius;

    public bool CastsShadow;

    public bool Expand;
    public float Darken = 1.0f;

    public byte PolyFixState;
    internal bool IsStagePiece;

    /// <summary>Paint finishes and outline style.</summary>
    public CarCosmetics? Cosmetics;

    /// <summary>The part of <paramref name="car"/> that applies to its wheels: outlines, without the gradient.</summary>
    internal static CarCosmetics? WheelCosmetics(CarCosmetics? car)
        => car is null
            ? null
            : new CarCosmetics
            {
                Stonecold = car.Stonecold,
                OutlineColor = car.OutlineColor
            };

    /// <summary>Model-space bounds of the undamaged polygons, for <see cref="Cosmetics"/> gradients.</summary>
    internal Vector3 BoundsCenter { get; private set; }
    internal Vector3 BoundsHalfSize { get; private set; }

    /// <summary>Editor-only overlay pipeline selection - see <see cref="PolyOverlayMode"/>. Ignored in the shadow pass.</summary>
    public PolyOverlayMode OverlayMode { get; set; } = PolyOverlayMode.None;

    public Mesh(Rad3d rad)
    {
        // make a copy of points for damageable meshes
        OriginalPolys = rad.Polys;
        Polys = [.. rad.Polys.Select(static poly => poly.SafeClone())];
        GroundAt = rad.Wheels.FirstOrDefault().Ground;

        ComputeBounds();
        BuildMesh();

        FileName = rad.FileName;
        MaxRadius = rad.MaxRadius;
        CastsShadow = rad.CastsShadow;
    }

    public Mesh(Mesh baseMesh)
    {
        // make a copy of points for damageable meshes
        Polys = Array.ConvertAll(baseMesh.Polys, static poly => poly.SafeClone());
        GroundAt = baseMesh.GroundAt;

        BoundsCenter = baseMesh.BoundsCenter;
        BoundsHalfSize = baseMesh.BoundsHalfSize;
        BuildMesh();

        FileName = baseMesh.FileName;
        ClonedMesh = baseMesh;
        MaxRadius = baseMesh.MaxRadius;
        CastsShadow = baseMesh.CastsShadow;
    }

    internal sealed record MeshData(
        (List<VertexPositionNormalColorCentroid> Data, List<uint> Indices)[] Submeshes,
        LineMesh.Prepared?[] Lines);

    internal sealed record Prepared(Rad3d Rad, Rad3dPoly[] Polygons, MeshData Data);

    internal static Prepared Prepare(Rad3d rad)
    {
        var polygons = rad.Polys.Select(static poly => poly.SafeClone()).ToArray();

        return new(rad, polygons, BuildData(polygons, rad.Polys));
    }

    internal Mesh(Prepared prepared)
    {
        var rad = prepared.Rad;
        OriginalPolys = rad.Polys;
        Polys = prepared.Polygons;
        GroundAt = rad.Wheels.FirstOrDefault().Ground;
        FileName = rad.FileName;
        MaxRadius = rad.MaxRadius;
        CastsShadow = rad.CastsShadow;
        ComputeBounds();
        Upload(prepared.Data);
    }

    private void ComputeBounds()
    {
        var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        var max = -min;

        foreach (var poly in Polys)

        foreach (var point in poly.Points)
        {
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }

        if (min.X > max.X)
            min = max = default;

        BoundsCenter = (min + max) * 0.5f;
        BoundsHalfSize = Vector3.Max((max - min) * 0.5f, new Vector3(1f, 1f, 1f));
    }

    [MemberNotNull(nameof(Submeshes), nameof(LineMeshes))]
    private void BuildMesh()
    {
        if (Submeshes != null)
        {
            foreach (var submesh in Submeshes)
            {
                submesh?.Dispose();
            }
        }

        if (LineMeshes != null)
        {
            foreach (var lineMesh in LineMeshes)
            {
                lineMesh?.Dispose();
            }
        }

        Upload(BuildData(Polys, OriginalPolys));
    }

    private static MeshData BuildData(Rad3dPoly[] polygons, IReadOnlyList<Rad3dPoly>? originals)
    {
        // The pristine colour of each paint slot: a poly burnt away from it loses its finish.
        Span<Color3?> slotColors = stackalloc Color3?[CarPaint.SlotCount];

        if (originals is not null)
        {
            foreach (var poly in originals)
            {
                if (poly.ColNum is >= 0 and < CarPaint.SlotCount)
                    slotColors[poly.ColNum.Value] ??= poly.Color;
            }
        }

        var submeshes = new (
            List<VertexPositionNormalColorCentroid> Data,
            List<uint> Indices
            )[(int)(PolyType.MaxValue + 1)];

        for (var i = 0; i < submeshes.Length; i++)
        {
            submeshes[i] = ([], []);
        }

        var lines = new OrderedDictionary<
            (Vector3 point0, Vector3 point1),
            (Rad3dPoly Poly, Vector3 Centroid, Vector3 Normal)
        >[(int)(LineType.MaxValue + 1)];

        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = new OrderedDictionary<
                (Vector3 point0, Vector3 point1),
                (Rad3dPoly Poly, Vector3 Centroid, Vector3 Normal)
            >(LineEqualityComparer.Instance);
        }

        var outlined = Array.Exists(polygons, static p => p.LineType == LineType.Flat);
        HashSet<(Vector3 point0, Vector3 point1)>? blinkEdges = null;

        foreach (var original in polygons)
        {
            if (!original.Blink)
                continue;

            blinkEdges ??= new(LineEqualityComparer.Instance);
            var poly = original with { Shade = PolyShading.Resolve(original, outlined) };

            for (var j = 0; j < poly.Points.Length; j++)
            {
                var edge = (poly.Points[j], poly.Points[(j + 1) % poly.Points.Length]);
                if (blinkEdges.Add(edge))
                    lines[(int)(poly.LineType ?? LineType.Flat)].Add(edge, (poly, poly.Centroid, poly.Normal));
            }
        }

        for (var i = 0; i < polygons.Length; i++)
        {
            var poly = polygons[i] with { Shade = PolyShading.Resolve(polygons[i], outlined) };
            var (shadeEdge0, shadeEdge1) = PolyShading.Encode(poly);

            var painted = poly.PolyType == PolyType.PaintedFlat;
            var (data, indices) = submeshes[(int)(painted ? PolyType.Flat : poly.PolyType)];

            var baseIndex = (uint)data.Count;
            float decalOffset = poly.DecalOffset; // Use the decal offset value from polygon
            var slot = PaintSlot(poly, slotColors);
            Color color = poly.Color;
            color.A = painted ? (byte)128 : SpeedFaceFlag(poly.Points);

            foreach (var point in poly.Points)
            {
                data.Add(
                    new VertexPositionNormalColorCentroid(
                        point,
                        poly.Normal,
                        poly.Centroid,
                        color,
                        decalOffset,
                        poly.Shiny ? new Vector2(poly.ShinyStrength, poly.ShinyBrightness) : Vector2.Zero,
                        slot,
                        shadeEdge0,
                        shadeEdge1
                    )
                );
            }

            for (var index = 0; index < poly.Triangles.Length; index += 3)
            {
                var i0 = poly.Triangles[index];
                var i1 = poly.Triangles[index + 1];
                var i2 = poly.Triangles[index + 2];

                indices.AddRange(i0 + baseIndex, i1 + baseIndex, i2 + baseIndex);
            }

            if (!poly.Blink && poly.LineType != null)
            {
                for (var j = 0; j < poly.Points.Length; j++)
                {
                    var p0 = poly.Points[j];
                    var p1 = poly.Points[(j + 1) % poly.Points.Length];
                    if (blinkEdges?.Contains((p0, p1)) != true)
                        lines[(int)poly.LineType].TryAdd((p0, p1), (poly, poly.Centroid, poly.Normal));
                }
            }
        }

        return new(submeshes, lines.Select(line => line.Count == 0 ? null : LineMesh.Prepare(line)).ToArray());
    }

    internal static byte SpeedFaceFlag(ReadOnlySpan<Vector3> points)
    {
        if (points.Length < 3)
            return 0;
        if (points[0].Y == points[1].Y && points[1].Y == points[2].Y)
            return 255;

        // Plane.d compares the products of projected and full edge lengths in both directions.
        float projected = 1, full = 1;

        for (int i = 0; i < 3; i++)
        {
            var edge = points[i] - points[(i + 1) % 3];
            full *= edge.LengthSquared();
            projected *= edge.X * edge.X + edge.Z * edge.Z;
        }

        return full > 0 && projected >= 0.97f * full ? (byte)255 : (byte)0;
    }

    private static float PaintSlot(Rad3dPoly poly, ReadOnlySpan<Color3?> slotColors)
    {
        if (poly.ColNum is not (>= 0 and < CarPaint.SlotCount))
            return -1;

        var slot = poly.ColNum.Value;

        // The tolerance absorbs the HSB round trip damage applies to every hit polygon.
        const int tolerance = 8;

        if (slotColors[slot] is { } original
            && (Math.Abs(original.R - poly.Color.R) > tolerance
                || Math.Abs(original.G - poly.Color.G) > tolerance
                || Math.Abs(original.B - poly.Color.B) > tolerance))
            return -1;

        return slot;
    }

    [MemberNotNull(nameof(Submeshes), nameof(LineMeshes))]
    private void Upload(MeshData prepared)
    {
        var submeshes = prepared.Submeshes;
        var lines = prepared.Lines;
        Submeshes = new Submesh[submeshes.Length];

        for (var i = 0; i < submeshes.Length; i++)
        {
            var (data, indices) = submeshes[i];
            var type = (PolyType)i;

            if (data.Count == 0 || indices.Count == 0)
                continue;

            Submeshes[i] = new Submesh(
                type,
                this,
                GameSparker.GraphicsDevice,
                CollectionsMarshal.AsSpan(data),
                CollectionsMarshal.AsSpan(indices)
            );
        }

        LineMeshes = new LineMesh[lines.Length];

        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i] is not { } lineData)
                continue;
            LineMeshes[i] = new LineMesh(this, GameSparker.GraphicsDevice, lineData, (LineType)i);
        }
    }

    /// <summary>
    /// Equality comparer that considers two lines equal if they have the same endpoints, regardless of order.
    /// </summary>
    private class LineEqualityComparer : IEqualityComparer<(Vector3 Point0, Vector3 Point1)>
    {
        public static LineEqualityComparer Instance { get; } = new();

        public bool Equals((Vector3 Point0, Vector3 Point1) x, (Vector3 Point0, Vector3 Point1) y)
        {
            return (x.Point0 == y.Point0 && x.Point1 == y.Point1) || (x.Point0 == y.Point1 && x.Point1 == y.Point0);
        }

        public int GetHashCode((Vector3 Point0, Vector3 Point1) obj)
        {
            return obj.Point0.GetHashCode() ^ obj.Point1.GetHashCode();
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public readonly record struct VertexPositionNormalColorCentroid(
        Vector3 Position,
        Vector3 Normal,
        Vector3 Centroid,
        Color Color,
        float DecalOffset,
        Vector2 Shiny,
        float Slot,
        Vector4 ShadeEdge0,
        Vector4 ShadeEdge1
    )
    {
        /// <summary>
        /// Position/Normal/Centroid float3s, Color as a packed byte4 (A selects Speed Edition brightness),
        /// DecalOffset float1, Shiny float2, Slot float1 and the <see cref="PolyShading.Encode"/> float4s -
        /// matches Poly.fx's <c>VertexShaderInput</c>,
        /// expressed against the graphics abstraction for <see cref="Graphics.PipelineDesc.VertexLayouts"/>.
        ///
        /// The list is written in Poly.fx's <em>declaration</em> order, not this struct's memory
        /// order, and those two differ: the struct holds Centroid before Color, the shader declares
        /// Color before Centroid. That ordering is load-bearing rather than cosmetic, because the
        /// GL backend numbers attribute locations by <em>position in this list</em> - so entry N here
        /// is location N in the compiled shader. Written in memory order, Color and Centroid land on
        /// each other's locations and every mesh renders with its vertex colours and its centroid
        /// swapped, which reads as torn or missing geometry rather than as a colour fault.
        ///
        /// This only became a hazard with the abstraction: FNA3D matched a vertex element to the
        /// shader by its (<c>usage</c>, <c>usageIndex</c>) pair, so the two fields could be listed in
        /// either order and still find their homes. The explicit byte offsets below are unchanged by
        /// the reordering, so nothing about the vertex data moves - only which location each is
        /// bound to. See GlPipelineState.AssignLocations for the positional contract.
        /// </summary>
        public static readonly VertexLayoutDesc VertexLayout = new(
            Attributes:
            [
                new VertexAttributeDesc("POSITION", 0, 0, VertexAttributeFormat.Float3),
                new VertexAttributeDesc("NORMAL", 0, 12, VertexAttributeFormat.Float3),
                new VertexAttributeDesc("COLOR", 0, 36, VertexAttributeFormat.Byte4Normalized),
                new VertexAttributeDesc("POSITION", 1, 24, VertexAttributeFormat.Float3),
                new VertexAttributeDesc("TEXCOORD", 0, 40, VertexAttributeFormat.Float1),
                new VertexAttributeDesc("TEXCOORD", 1, 44, VertexAttributeFormat.Float2),
                new VertexAttributeDesc("TEXCOORD", 2, 52, VertexAttributeFormat.Float1),
                new VertexAttributeDesc("TEXCOORD", 9, 56, VertexAttributeFormat.Float4),
                new VertexAttributeDesc("TEXCOORD", 10, 72, VertexAttributeFormat.Float4),
            ],
            StrideInBytes: 88
        );
    }

    /// <summary>Set while many changes are made at once; call <see cref="RebuildMesh"/> after clearing it.</summary>
    internal bool HoldRebuilds { get; set; }

    public void RebuildMesh()
    {
        if (!HoldRebuilds)
            BuildMesh();
    }

    public void SubmitRenderables(
        RenderQueue queue,
        Lighting? lighting,
        bool finish,
        BoundingSphere boundingSphere,
        RenderBucket renderBucket,
        Matrix matrixWorld,
        long layer = 0,
        bool getsShadowed = false,
        float alphaOverride = 1.0f,
        bool isFullbright = false,
        bool glow = false
    )
    {
        if (!queue.IsVisible(boundingSphere))
            return;

        var instanceData = new InstanceData(matrixWorld, layer, getsShadowed, alphaOverride, isFullbright, glow);
        var translucent = alphaOverride < 1f || OverlayMode != PolyOverlayMode.None;

        foreach (var submesh in Submeshes)
        {
            if (submesh != null && (submesh.PolyType != PolyType.Finish || finish))
            {
                queue.AddInstanced(
                    submesh,
                    instanceData,
                    SortKey.Create(
                        renderBucket,
                        translucent || submesh.PolyType == PolyType.Glass && World.TransparentGlass
                            ? SortKey.Translucent
                            : SortKey.Faces
                    )
                );
            }
        }

        // HideOutlines is handled on the CPU by not submitting line meshes. Other distance
        // behavior remains in the shader because it depends on each line's centroid.

        if (lighting?.IsCreateShadowMap != true
            && World.DistantOutlineBehavior != DistantOutlineBehavior.HideOutlines
            && LineMeshes != null)
        {
            foreach (var lineMesh in LineMeshes)
            {
                if (lineMesh != null)
                {
                    queue.AddInstanced(
                        lineMesh,
                        instanceData,
                        SortKey.Create(renderBucket, translucent ? SortKey.Translucent : SortKey.Outlines)
                    );
                }
            }
        }
    }

    private static void ReleaseUnmanagedResources()
    {
    }

    protected virtual void Dispose(bool disposing)
    {
        ReleaseUnmanagedResources();

        if (disposing)
        {
            foreach (var submesh in Submeshes)
            {
                submesh?.Dispose();
            }

            if (LineMeshes != null)
            {
                foreach (var lineMesh in LineMeshes)
                {
                    lineMesh?.Dispose();
                }
            }
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
