using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;

namespace NFMWorld;

/// <summary>
/// Collision/wireframe/gizmo debug overlays for the (currently unreachable - see
/// <c>StageEditorPhase</c>'s own scope note) stage editor. Converted off XNA's <c>BasicEffect</c>/
/// <c>GraphicsDevice.DrawUserPrimitives</c> onto the same hand-authored <c>Particle.fx</c> module
/// the particle-effect renderers already use (see <see cref="Effects.DebugLinePipeline"/>/
/// <see cref="Effects.DebugGhostFillPipeline"/>'s doc comment) - it's the same World/View/Projection
/// + vertex-color shape these methods need, just with LineList topology and depth-disabled state
/// instead of TriangleList. Vertex/index data is rebuilt fresh every call (matching the old code's
/// own per-call array rebuilds) into growable dynamic <see cref="IBuffer"/>s, following
/// <c>AbstractionNvgRenderer.EnsureVertexBuffer</c>'s grow-by-1.5x pattern.
/// </summary>
public static class Debug
{
    private static PositionColorVertex[] _selectionOutlineVertices = [];
    private static readonly Dictionary<Rad3d, Vector3[]> SelectionOutlineLocalEdges = new(ReferenceEqualityComparer.Instance);

    private static IBuffer? _lineVertexBuffer;
    private static int _lineVertexCapacity;
    private static IBuffer? _fillVertexBuffer;
    private static int _fillVertexCapacity;
    private static IBuffer? _fillIndexBuffer;
    private static int _fillIndexCapacity;

    private static IBuffer EnsureLineBuffer(IGraphicsDevice device, int vertexCount)
    {
        if (vertexCount > _lineVertexCapacity)
        {
            _lineVertexBuffer?.Dispose();
            _lineVertexCapacity = (int)(vertexCount * 1.5f) + 16;
            _lineVertexBuffer = device.CreateBuffer(
                new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, _lineVertexCapacity * PositionColorVertex.Stride)
            );
        }

        return _lineVertexBuffer!;
    }

    internal static void DrawLines(
        ICommandBuffer cb,
        IGraphicsDevice device,
        ReadOnlySpan<PositionColorVertex> vertices,
        Matrix world,
        Matrix view,
        Matrix projection
    )
    {
        if (vertices.Length == 0)
            return;

        var buffer = EnsureLineBuffer(device, vertices.Length);
        cb.UpdateBuffer(buffer, MemoryMarshal.AsBytes(vertices));

        cb.SetPipeline(Effects.DebugLinePipeline);
        cb.SetVertexBuffer(0, buffer, PositionColorVertex.Stride);
        Effects.ParticleParameters.World.SetValue(cb, world);
        Effects.ParticleParameters.View.SetValue(cb, view);
        Effects.ParticleParameters.Projection.SetValue(cb, projection);
        cb.Draw(0, vertices.Length / 2);
    }

    /// <summary>
    /// Draws axis-aligned wire boxes as thick lines, for the stage editor's selected-wall highlight.
    /// The thickening is the same 5-offset trick <see cref="RenderGizmo"/> uses, but with the
    /// offsets applied in <b>world units</b> along the camera's right/up axes (the constant 6f) -
    /// not the gizmo's screen-space thickness - because that is what the pre-migration highlight
    /// did, and it is what makes the segments read as one chunky outline from any distance.
    /// Depth testing is off (<see cref="Effects.DebugLinePipeline"/>), matching the old
    /// <c>DepthStencilState.None</c> override this replaced.
    /// </summary>
    public static void RenderWireBoxes(
        ICommandBuffer cb,
        IGraphicsDevice device,
        ReadOnlySpan<(Vector3 Min, Vector3 Max)> boxes,
        Color color,
        Camera activeCamera
    )
    {
        if (boxes.Length == 0)
            return;

        // 12 edges per box, 2 vertices each.
        var vertices = new PositionColorVertex[boxes.Length * 24];
        var cursor = 0;

        foreach (var (min, max) in boxes)
        {
            AddWireBoxEdges(vertices.AsSpan(), ref cursor, min, max, color);
        }

        var camRight = new Vector3(activeCamera.ViewMatrix.M11, activeCamera.ViewMatrix.M21, activeCamera.ViewMatrix.M31);
        var camUp = new Vector3(activeCamera.ViewMatrix.M12, activeCamera.ViewMatrix.M22, activeCamera.ViewMatrix.M32);
        const float s = 6f;
        Span<Vector3> offsets = [Vector3.Zero, camRight * s, camRight * -s, camUp * s, camUp * -s];

        var baseVertices = vertices.AsSpan(0, cursor);
        var offsetVertices = new PositionColorVertex[cursor];

        foreach (var offset in offsets)
        {
            if (offset == Vector3.Zero)
            {
                DrawLines(cb, device, baseVertices, Matrix.Identity, activeCamera.ViewMatrix, activeCamera.ProjectionMatrix);

                continue;
            }

            for (var i = 0; i < cursor; i++)
            {
                offsetVertices[i] = new PositionColorVertex(baseVertices[i].Position + offset, baseVertices[i].Color);
            }

            DrawLines(cb, device, offsetVertices, Matrix.Identity, activeCamera.ViewMatrix, activeCamera.ProjectionMatrix);
        }
    }

    internal static void AddWireBoxEdges(Span<PositionColorVertex> verts, ref int cursor, Vector3 min, Vector3 max, Color color)
    {
        var p000 = new Vector3(min.X, min.Y, min.Z);
        var p001 = new Vector3(min.X, min.Y, max.Z);
        var p010 = new Vector3(min.X, max.Y, min.Z);
        var p011 = new Vector3(min.X, max.Y, max.Z);
        var p100 = new Vector3(max.X, min.Y, min.Z);
        var p101 = new Vector3(max.X, min.Y, max.Z);
        var p110 = new Vector3(max.X, max.Y, min.Z);
        var p111 = new Vector3(max.X, max.Y, max.Z);

        // Bottom rectangle
        Edge(verts, ref cursor, p000, p001, color);
        Edge(verts, ref cursor, p001, p101, color);
        Edge(verts, ref cursor, p101, p100, color);
        Edge(verts, ref cursor, p100, p000, color);

        // Top rectangle
        Edge(verts, ref cursor, p010, p011, color);
        Edge(verts, ref cursor, p011, p111, color);
        Edge(verts, ref cursor, p111, p110, color);
        Edge(verts, ref cursor, p110, p010, color);

        // Vertical edges
        Edge(verts, ref cursor, p000, p010, color);
        Edge(verts, ref cursor, p001, p011, color);
        Edge(verts, ref cursor, p100, p110, color);
        Edge(verts, ref cursor, p101, p111, color);

        static void Edge(Span<PositionColorVertex> verts, ref int cursor, Vector3 a, Vector3 b, Color color)
        {
            verts[cursor++] = new PositionColorVertex(a, color);
            verts[cursor++] = new PositionColorVertex(b, color);
        }
    }

    public static void RenderHighlights(
        ICommandBuffer cb,
        IGraphicsDevice device,
        IEnumerable<StageObject> pieces,
        Camera activeCamera
    )
    {
        int neededVertices = 0;

        foreach (var piece in pieces)
        {
            neededVertices += 24;
        }

        if (neededVertices == 0)
            return;

        if (_selectionOutlineVertices.Length < neededVertices)
            _selectionOutlineVertices = new PositionColorVertex[neededVertices];

        var color = new Color(1.0f, 1.0f, 0.0f, 1.0f);
        int cursor = 0;

        foreach (var piece in pieces)
        {
            var rotationMatrix = piece.LocalTransform;

            var position = new Vector3(
                (float)piece.Position.X,
                (float)piece.Position.Y,
                (float)piece.Position.Z
            );

            var localOutline = GetOrCreateOutlineEdges(piece.Rad);

            for (int i = 0; i < localOutline.Length; i++)
            {
                var world = Vector3.Transform(localOutline[i], rotationMatrix) + position;
                _selectionOutlineVertices[cursor++] = new PositionColorVertex(world, color);
            }
        }

        if (cursor == 0)
            return;

        DrawLines(
            cb,
            device,
            _selectionOutlineVertices.AsSpan(0, cursor),
            Matrix.Identity,
            activeCamera.ViewMatrix,
            activeCamera.ProjectionMatrix
        );
    }

    private static Vector3[] GetOrCreateOutlineEdges(Rad3d rad)
    {
        if (SelectionOutlineLocalEdges.TryGetValue(rad, out var cached))
            return cached;

        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float minZ = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;
        float maxZ = float.MinValue;

        foreach (var poly in rad.Polys)
        {
            foreach (var p in poly.Points)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                minZ = Math.Min(minZ, p.Z);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
                maxZ = Math.Max(maxZ, p.Z);
            }
        }

        // Fallback for malformed assets with no poly points.

        if (minX > maxX)
        {
            float r = rad.MaxRadius > 0 ? rad.MaxRadius : 500f;
            minX = -r;
            minY = -r;
            minZ = -r;
            maxX = r;
            maxY = r;
            maxZ = r;
        }

        var c0 = new Vector3(minX, minY, minZ);
        var c1 = new Vector3(maxX, minY, minZ);
        var c2 = new Vector3(maxX, maxY, minZ);
        var c3 = new Vector3(minX, maxY, minZ);
        var c4 = new Vector3(minX, minY, maxZ);
        var c5 = new Vector3(maxX, minY, maxZ);
        var c6 = new Vector3(maxX, maxY, maxZ);
        var c7 = new Vector3(minX, maxY, maxZ);

        // 12 line segments represented as 24 vertices.
        var lines = new[]
        {
            c0, c1, c1, c2, c2, c3, c3, c0,
            c4, c5, c5, c6, c6, c7, c7, c4,
            c0, c4, c1, c5, c2, c6, c3, c7
        };

        SelectionOutlineLocalEdges[rad] = lines;

        return lines;
    }

    private static IEnumerable<(GizmoAxis Axis, Vector3 A, Vector3 B)> RingSegments(
        Vector3 pivot,
        float radius,
        f64Euler? frame
    )
    {
        const int steps = 48;

        foreach (var axis in RotationAxes)
        {
            if (!frame.HasValue && axis != GizmoAxis.RotY)
                continue;
            var basis = PieceGizmo.RingFrame(axis, frame.GetValueOrDefault());
            var size = radius * (axis == GizmoAxis.RotX ? 0.84f : axis == GizmoAxis.RotZ ? 1.16f : 1f);
            var previous = pivot + PieceGizmo.RingPoint(axis, basis, 0) * size;

            for (int i = 1; i <= steps; i++)
            {
                var next = pivot + PieceGizmo.RingPoint(axis, basis, MathF.Tau * i / steps) * size;

                yield return (axis, previous, next);
                previous = next;
            }
        }
    }

    private static readonly GizmoAxis[] RotationAxes = [GizmoAxis.RotY, GizmoAxis.RotX, GizmoAxis.RotZ];

    public static void RenderGizmo(
        ICommandBuffer cb,
        IGraphicsDevice device,
        Vector3 gizmoPos,
        Camera activeCamera,
        ref GizmoAxis gizmoHovered,
        ref GizmoAxis gizmoDragging,
        Vector2 mousePos,
        f64Euler? pieceFrame = null
    )
    {
        var piecePos = gizmoPos;
        var gizmoMetrics = ComputeGizmoMetrics(piecePos, activeCamera);
        UpdateGizmoHover(piecePos, gizmoMetrics, ref gizmoDragging, ref gizmoHovered, activeCamera, mousePos, pieceFrame);
        var xEnd = piecePos + new Vector3(gizmoMetrics.ArrowLength, 0, 0);
        // Y arrow points up in world space (negative Y in FNA because Y is flipped)
        var yEnd = piecePos + new Vector3(0, -gizmoMetrics.ArrowLength, 0);
        var zEnd = piecePos + new Vector3(0, 0, gizmoMetrics.ArrowLength);

        // Colors: red=X, yellow=Y(up), blue=Z, green=RotY ring
        var colX = gizmoHovered == GizmoAxis.X || gizmoDragging == GizmoAxis.X
            ? new Color(1f, 0.6f, 0.6f, 1f)
            : new Color(1f, 0.1f, 0.1f, 1f);
        var colY = gizmoHovered == GizmoAxis.Y || gizmoDragging == GizmoAxis.Y
            ? new Color(1f, 1f, 0.6f, 1f)
            : new Color(1f, 0.9f, 0.1f, 1f);
        var colZ = gizmoHovered == GizmoAxis.Z || gizmoDragging == GizmoAxis.Z
            ? new Color(0.6f, 0.6f, 1f, 1f)
            : new Color(0.1f, 0.1f, 1f, 1f);
        var colRot = gizmoHovered == GizmoAxis.RotY || gizmoDragging == GizmoAxis.RotY
            ? new Color(0.6f, 1f, 0.6f, 1f)
            : new Color(0.1f, 0.9f, 0.1f, 1f);

        // Arrowhead side fins and tip offsets for each axis
        var xSide = new Vector3(0, gizmoMetrics.ArrowThickness * 2, 0);
        var ySide = new Vector3(gizmoMetrics.ArrowThickness * 2, 0, 0);
        var zSide = new Vector3(gizmoMetrics.ArrowThickness * 2, 0, 0);
        var xTipOffset = new Vector3(gizmoMetrics.ArrowLength * 0.15f, 0, 0);
        var yTipOffset = new Vector3(0, -gizmoMetrics.ArrowLength * 0.15f, 0); // negative = upward
        var zTipOffset = new Vector3(0, 0, gizmoMetrics.ArrowLength * 0.15f);

        List<PositionColorVertex> verts =
        [
            new(piecePos, colX),
            new(xEnd, colX),
            // X arrowhead
            new(xEnd - xTipOffset + xSide, colX),
            new(xEnd, colX),
            new(xEnd - xTipOffset - xSide, colX),
            new(xEnd, colX),
            // Y arrow shaft (points up)
            new(piecePos, colY),
            new(yEnd, colY),
            // Y arrowhead
            new(yEnd - yTipOffset + ySide, colY),
            new(yEnd, colY),
            new(yEnd - yTipOffset - ySide, colY),
            new(yEnd, colY),
            // Z arrow shaft
            new(piecePos, colZ),
            new(zEnd, colZ),
            // Z arrowhead
            new(zEnd - zTipOffset + zSide, colZ),
            new(zEnd, colZ),
            new(zEnd - zTipOffset - zSide, colZ),
            new(zEnd, colZ)
        ];

        foreach (var (axis, a, b) in RingSegments(piecePos, gizmoMetrics.RotRadius, pieceFrame))
        {
            var color = axis switch
            {
                GizmoAxis.RotX => new Color(1f, 0.25f, 0.18f, 1f),
                GizmoAxis.RotZ => new Color(0.2f, 0.55f, 1f, 1f),
                _ => colRot
            };
            if (axis == gizmoHovered || axis == gizmoDragging)
                color = new Color(1f, 1f, 1f, 1f);
            verts.Add(new(a, color));
            verts.Add(new(b, color));
        }

        // Compute camera-relative perpendicular offsets so lines appear ~5px wide at any distance.
        // Camera right/up come from the columns of the view matrix (orthonormal rotation part).
        float dist = Vector3.Distance(activeCamera.Position, piecePos);
        float halfFovRad = activeCamera is PerspectiveCamera perspectiveCamera
            ? perspectiveCamera.Fov * MathF.PI / 180f * 0.5f
            : 60f;
        // World units that map to 1 screen pixel at this distance
        float pixelSize = dist * MathF.Tan(halfFovRad) * 2f / GameSparker.Game.Window.Height;
        float s = pixelSize * 2f; // 2 px each side = ~5px total visual width
        var camRight = new Vector3(activeCamera.ViewMatrix.M11, activeCamera.ViewMatrix.M21, activeCamera.ViewMatrix.M31);
        var camUp = new Vector3(activeCamera.ViewMatrix.M12, activeCamera.ViewMatrix.M22, activeCamera.ViewMatrix.M32);

        if (pieceFrame.HasValue)
        {
            var color = gizmoHovered == GizmoAxis.Scale || gizmoDragging == GizmoAxis.Scale
                ? new Color(1f, 1f, 1f, 1f) : new Color(1f, 0.35f, 1f, 1f);
            var right = camRight * (10 * pixelSize);
            var up = camUp * (10 * pixelSize);
            Vector3[] corners = [piecePos + right, piecePos + up, piecePos - right, piecePos - up];

            for (int i = 0; i < 4; i++)
            {
                verts.Add(new(corners[i], color));
                verts.Add(new(corners[(i + 1) % 4], color));
            }
        }

        var arr = verts.ToArray();
        var thickOffsets = new[]
        {
            Vector3.Zero,
            camRight * s, camRight * -s,
            camUp * s, camUp * -s,
        };

        foreach (var offset in thickOffsets)
        {
            var offsetArr = offset == Vector3.Zero
                ? arr
                : arr.Select(v => new PositionColorVertex(v.Position + offset, v.Color)).ToArray();
            DrawLines(cb, device, offsetArr, Matrix.Identity, activeCamera.ViewMatrix, activeCamera.ProjectionMatrix);
        }
    }

    public static void UpdateGizmoHover(
        Vector3 piecePos,
        GizmoMetrics gizmoMetrics,
        ref GizmoAxis gizmoDragging,
        ref GizmoAxis gizmoHovered,
        Camera activeCamera,
        Vector2 mousePos,
        f64Euler? pieceFrame = null
    )
    {
        if (gizmoDragging != GizmoAxis.None)
            return;

        float closestDist = 20f; // hover threshold in pixels
        gizmoHovered = GizmoAxis.None;

        if (pieceFrame.HasValue
            && WorldToScreen(piecePos, out var center, activeCamera)
            && Vector2.DistanceSquared(mousePos, center) <= 144)
        {
            gizmoHovered = GizmoAxis.Scale;

            return;
        }

        // Check X arrow

        if (WorldToScreen(piecePos, out var ss0, activeCamera)
            && WorldToScreen(piecePos + new Vector3(gizmoMetrics.ArrowLength, 0, 0), out var ss1, activeCamera))
        {
            float d = DistanceToSegment(mousePos, ss0, ss1);

            if (d < closestDist)
            {
                closestDist = d;
                gizmoHovered = GizmoAxis.X;
            }
        }

        // Check Y arrow (up)

        if (WorldToScreen(piecePos, out ss0, activeCamera)
            && WorldToScreen(piecePos + new Vector3(0, -gizmoMetrics.ArrowLength, 0), out ss1, activeCamera))
        {
            float d = DistanceToSegment(mousePos, ss0, ss1);

            if (d < closestDist)
            {
                closestDist = d;
                gizmoHovered = GizmoAxis.Y;
            }
        }

        // Check Z arrow

        if (WorldToScreen(piecePos, out ss0, activeCamera)
            && WorldToScreen(piecePos + new Vector3(0, 0, gizmoMetrics.ArrowLength), out ss1, activeCamera))
        {
            float d = DistanceToSegment(mousePos, ss0, ss1);

            if (d < closestDist)
            {
                closestDist = d;
                gizmoHovered = GizmoAxis.Z;
            }
        }

        foreach (var (axis, a, b) in RingSegments(piecePos, gizmoMetrics.RotRadius, pieceFrame))
        {
            if (!WorldToScreen(a, out ss0, activeCamera) || !WorldToScreen(b, out ss1, activeCamera))
                continue;
            float d = DistanceToSegment(mousePos, ss0, ss1);

            if (d < closestDist)
            {
                closestDist = d;
                gizmoHovered = axis;
            }
        }
    }

    public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var ap = p - a;
        float t = Vector2.Dot(ap, ab) / Vector2.Dot(ab, ab);
        t = Math.Clamp(t, 0f, 1f);

        return Vector2.Distance(p, a + t * ab);
    }

    // Project a world-space point to screen coordinates (returns false if behind camera)
    public static bool WorldToScreen(Vector3 worldPos, out Vector2 screenPos, Camera activeCamera)
    {
        var width = GameSparker.Game.Window.Width;
        var height = GameSparker.Game.Window.Height;
        var clip = Vector4.Transform(new Vector4(worldPos, 1f), activeCamera.ViewMatrix * activeCamera.ProjectionMatrix);
        screenPos = default;

        if (clip.W <= 0f)
            return false;
        var ndc = new Vector3(clip.X / clip.W, clip.Y / clip.W, clip.Z / clip.W);
        screenPos = new Vector2(
            (ndc.X + 1f) * 0.5f * width,
            (1f - ndc.Y) * 0.5f * height
        );

        return true;
    }

    private const float GIZMO_ARROW_LENGTH = 600f;
    private const float GIZMO_ARROW_THICKNESS = 12f;
    private const float GIZMO_ROT_RADIUS = 400f;
    private const float GIZMO_TARGET_AXIS_PIXELS = 120f;
    private const float GIZMO_MAX_SCALE = 8f;

    public static GizmoMetrics ComputeGizmoMetrics(Vector3 piecePos, Camera activeCamera)
    {
        float scale = 1f;

        if (TryGetProjectedAxisLength(piecePos, GIZMO_ARROW_LENGTH, out var axisPx, activeCamera) && axisPx > 1f)
        {
            // Keep the gizmo readable at long distances by targeting a minimum on-screen axis length.
            scale = Math.Clamp(GIZMO_TARGET_AXIS_PIXELS / axisPx, 1f, GIZMO_MAX_SCALE);
        }

        return new GizmoMetrics(
            GIZMO_ARROW_LENGTH * scale,
            GIZMO_ARROW_THICKNESS * scale,
            GIZMO_ROT_RADIUS * scale
        );
    }

    public static bool TryGetProjectedAxisLength(
        Vector3 piecePos,
        float axisLength,
        out float projectedAxisLength,
        Camera activeCamera
    )
    {
        projectedAxisLength = 0f;

        if (!WorldToScreen(piecePos, out var ss0, activeCamera))
            return false;

        if (WorldToScreen(piecePos + new Vector3(axisLength, 0, 0), out var ssX, activeCamera))
            projectedAxisLength = Math.Max(projectedAxisLength, Vector2.Distance(ss0, ssX));
        if (WorldToScreen(piecePos + new Vector3(0, -axisLength, 0), out var ssY, activeCamera))
            projectedAxisLength = Math.Max(projectedAxisLength, Vector2.Distance(ss0, ssY));
        if (WorldToScreen(piecePos + new Vector3(0, 0, axisLength), out var ssZ, activeCamera))
            projectedAxisLength = Math.Max(projectedAxisLength, Vector2.Distance(ss0, ssZ));

        return projectedAxisLength > 0f;
    }

    public static void RenderGhost(
        ICommandBuffer cb,
        IGraphicsDevice device,
        Rad3d rad,
        Matrix world,
        Color fillColor,
        Color wireColor,
        Camera activeCamera
    )
        => RenderGhosts(cb, device, rad, [new GhostInstance(world, fillColor, wireColor)], activeCamera);

    public readonly record struct GhostInstance(Matrix World, Color FillColor, Color WireColor);

    public static void RenderGhosts(
        ICommandBuffer cb,
        IGraphicsDevice device,
        Rad3d rad,
        ReadOnlySpan<GhostInstance> instances,
        Camera activeCamera
    )
    {
        var view = activeCamera.ViewMatrix;
        var projection = activeCamera.ProjectionMatrix;

        // Semi-transparent fill (both faces so it looks solid from any angle)
        var fillVerts = new List<PositionColorVertex>();
        var fillInds = new List<uint>();
        var wireVerts = new List<PositionColorVertex>();

        foreach (var instance in instances)
        {
            foreach (var poly in rad.Polys)
            {
                var startIndex = fillVerts.Count;
                foreach (var point in poly.Points)
                    fillVerts.Add(new PositionColorVertex(Vector3.Transform(point, instance.World), instance.FillColor));

                foreach (var idx in poly.Triangles)
                    fillInds.Add((uint)startIndex + idx);

                if (poly.Points.Length < 2)
                    continue;

                for (var i = 0; i < poly.Points.Length; i++)
                {
                    var next = (i + 1) % poly.Points.Length;
                    wireVerts.Add(new PositionColorVertex(fillVerts[startIndex + i].Position, instance.WireColor));
                    wireVerts.Add(new PositionColorVertex(fillVerts[startIndex + next].Position, instance.WireColor));
                }
            }
        }

        if (fillInds.Count > 0)
        {
            var vertices = CollectionsMarshal.AsSpan(fillVerts);
            var indices = CollectionsMarshal.AsSpan(fillInds);

            if (vertices.Length > _fillVertexCapacity)
            {
                _fillVertexBuffer?.Dispose();
                _fillVertexCapacity = (int)(vertices.Length * 1.5f) + 16;
                _fillVertexBuffer = device.CreateBuffer(
                    new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, _fillVertexCapacity * PositionColorVertex.Stride)
                );
            }

            cb.UpdateBuffer(_fillVertexBuffer!, MemoryMarshal.AsBytes(vertices));

            if (indices.Length > _fillIndexCapacity)
            {
                _fillIndexBuffer?.Dispose();
                _fillIndexCapacity = (int)(indices.Length * 1.5f) + 16;
                _fillIndexBuffer = device.CreateBuffer(
                    new BufferDesc(BufferKind.Index, BufferUsage.Dynamic, _fillIndexCapacity * sizeof(uint), IndexFormat.UInt32)
                );
            }

            cb.UpdateBuffer(_fillIndexBuffer!, MemoryMarshal.AsBytes(indices));

            cb.SetPipeline(Effects.DebugGhostFillPipeline);
            cb.SetVertexBuffer(0, _fillVertexBuffer!, PositionColorVertex.Stride);
            cb.SetIndexBuffer(_fillIndexBuffer!);
            Effects.ParticleParameters.World.SetValue(cb, Matrix.Identity);
            Effects.ParticleParameters.View.SetValue(cb, view);
            Effects.ParticleParameters.Projection.SetValue(cb, projection);
            cb.DrawIndexed(0, 0, indices.Length / 3);
        }

        DrawLines(cb, device, CollectionsMarshal.AsSpan(wireVerts), Matrix.Identity, view, projection);
    }
}

public readonly record struct GizmoMetrics(float ArrowLength, float ArrowThickness, float RotRadius);
