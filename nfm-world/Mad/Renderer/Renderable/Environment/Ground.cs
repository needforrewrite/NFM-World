using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using BoundingSphere = Maxine.Extensions.Mathematics.BoundingSphere;

namespace NFMWorld;

public class Ground : Transform, IRenderable, IImmediateRenderElement, IDisposable
{
    internal sealed class Prepared
    {
        internal Vector4 LandBounds;
        internal Vector4 WaterBounds;
        internal float WaterDepthBase;
        internal bool OceanOnly;
        internal int GroundHeight;
        internal int? WaterY;
        internal StageLoader? SourceStage;
        internal StageTerrain? Paint;
        internal bool Sculpted;
        internal bool TransparentWater;
        internal int LandTriangles, TriangleCount, SeaTriangles, SeabedTriangles;
        internal bool HasLake, Beach;
        internal Vector4[]? Regions;
        internal EnvironmentMeshData.BeachCells? BeachCells;
        internal readonly List<Prepared> Additional = [];
        internal PositionColorVertex[] Vertices = [];
    }

    private readonly IGraphicsDevice _graphicsDevice;
    private readonly IBuffer _vertexBuffer;
    private readonly BoundingSphere _islandSphere;
    private readonly int _triangleCount;
    private readonly int _seaTriangles;
    private readonly int _seabedTriangles;
    private readonly bool _transparentWater;
    private readonly WaterElement _waterElement;
    private readonly List<Ground> _additional = [];
    internal Vector4[]? Regions { get; }
    internal bool OceanOnly { get; }
    private readonly int _groundHeight;

    public override IReadOnlyList<ITransform> ChildTransforms => [];

    internal Vector4 LandBounds { get; }
    internal Vector4 WaterBounds { get; }
    internal float WaterDepthBase { get; }

    internal bool Sculpted { get; }

    /// <summary>
    /// Whether this is one endless level plane. The stencil buffer then lets each pixel be shaded once: solid meshes
    /// are drawn first, then the ground polys, and the plane fills in what they left.
    /// </summary>
    internal bool IsFlat => !Sculpted && !OceanOnly && !_waterY.HasValue && Regions == null && LandBounds == default;

    private readonly int? _waterY;
    private readonly StageLoader? _stage;
    private readonly StageTerrain? _paint;
    private GroundPolys? _polySource, _draped;
    private readonly EnvironmentMeshData.BeachCells? _beachCells;
    private GroundPolys? _beachPolys;

    internal GroundPolys SurfacePolys(GroundPolys source)
    {
        if ((!Sculpted && !_beach) || source.Source is not { } mesh)
            return source;

        if (_polySource != source)
        {
            var next = Sculpted ? new GroundPolys(
                _graphicsDevice,
                mesh.Drape(_stage!.Terrain, _paint),
                terrainWater: _waterY ?? 1000000,
                painted: _paint != null,
                regions: Regions
            ) : null;
            _beachPolys?.Dispose();
            _beachPolys = _beachCells?.Drape(mesh) is { } shore
                ? new GroundPolys(
                    _graphicsDevice,
                    shore,
                    terrainWater: _waterY,
                    beach: true,
                    regions: Regions
                ) : null;
            _draped?.Dispose();
            _draped = next;
            _polySource = source;
        }

        return _draped ?? source;
    }

    internal void SetPreparedDrape(GroundPolys source, EnvironmentMeshData? draped, EnvironmentMeshData? beach)
    {
        _draped?.Dispose();
        _beachPolys?.Dispose();
        _draped = draped is null
            ? null
            : new GroundPolys(
                _graphicsDevice,
                draped,
                terrainWater: _waterY ?? 1000000,
                painted: _paint != null,
                regions: Regions
            );
        _beachPolys = beach is null
            ? null
            : new GroundPolys(
                _graphicsDevice,
                beach,
                terrainWater: _waterY,
                beach: true,
                regions: Regions
            );
        _polySource = source;
    }

    internal GroundPolys? BeachPolys => _beachPolys;
    internal int IslandCount => _additional.Count;

    internal void ReplaceIsland(int index, Ground island)
    {
        if ((uint)index >= (uint)_additional.Count)
            return;

        _additional[index].Dispose();
        _additional[index] = island;
    }

    private readonly int _landTriangles;
    private readonly bool _hasLake;
    private readonly bool _beach;

    private int SoilStyle =>
        _paint != null ? -4
        : Sculpted ? 1
        : _stage is { FlatIsland: true } && _waterY.HasValue ? -8
        : 0;

    private Vector4 BorderBoundsValue
    {
        get
        {
            if (_stage?.wallDefs is not { Count: > 0 } walls)
                return Vector4.Zero;
            float left = float.NaN, right = float.NaN, bottom = float.NaN, top = float.NaN;

            foreach (var wall in walls)

                switch (wall.Direction)
                {
                    case WallDirection.Left: left = wall.Position; break;
                    case WallDirection.Right: right = wall.Position; break;
                    case WallDirection.Bottom: bottom = wall.Position; break;
                    case WallDirection.Top: top = wall.Position; break;
                }

            var l = float.IsNaN(left) ? LandBounds.X : left;
            var r = float.IsNaN(right) ? LandBounds.Z : right;
            var b = float.IsNaN(bottom) ? LandBounds.Y : bottom;
            var t = float.IsNaN(top) ? LandBounds.W : top;

            return r > l && t > b ? new Vector4(l, b, r, t) : Vector4.Zero;
        }
    }

    public Ground(IGraphicsDevice graphicsDevice, Vector4 bounds = default, StageLoader? stage = null)
        : this(graphicsDevice, World.Ground, (Color)World.GroundColor.Snap(World.Snap), bounds, stage)
    {
    }

    internal Ground(IGraphicsDevice graphicsDevice, int groundHeight, Color color, Vector4 bounds, StageLoader? stage)
        : this(graphicsDevice, Prepare(groundHeight, color, bounds, stage), stage)
    {
    }

    internal Ground(IGraphicsDevice graphicsDevice, Prepared data, StageLoader? renderStage = null)
    {
        _graphicsDevice = graphicsDevice;
        LandBounds = data.LandBounds;
        WaterBounds = data.WaterBounds;
        WaterDepthBase = data.WaterDepthBase;
        OceanOnly = data.OceanOnly;
        Regions = data.Regions;
        _groundHeight = data.GroundHeight;
        _waterY = data.WaterY;
        _stage = renderStage ?? data.SourceStage;
        _paint = renderStage is not null
            ? (renderStage.SandMap.Count > 0 ? renderStage.SandMap : null)
            : data.Paint;
        Sculpted = data.Sculpted;
        _beachCells = data.BeachCells;
        _beach = data.Beach;
        _hasLake = data.HasLake;
        _landTriangles = data.LandTriangles;
        _triangleCount = data.TriangleCount;
        _seaTriangles = data.SeaTriangles;
        _seabedTriangles = data.SeabedTriangles;
        _transparentWater = data.TransparentWater && data.WaterY.HasValue;
        _waterElement = new WaterElement(this);
        var vertexBytes = MemoryMarshal.AsBytes(data.Vertices.AsSpan());
        _vertexBuffer = graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Immutable, vertexBytes.Length),
            vertexBytes
        );
        _islandSphere = IslandSphere(data);
        foreach (var child in data.Additional)
            _additional.Add(new Ground(graphicsDevice, child, _stage));
    }

    private static BoundingSphere IslandSphere(Prepared data)
    {
        int count = data.Vertices.Length;

        if (count == 0)
        {
            var b = data.LandBounds;
            var center = new Vector3((b.X + b.Z) * 0.5f, data.WaterY ?? data.GroundHeight, (b.Y + b.W) * 0.5f);
            float radius = MathF.Max(1f, MathF.Max(b.Z - b.X, b.W - b.Y) * 0.5f);

            return new BoundingSphere(center, radius);
        }

        var min = data.Vertices[0].Position;
        var max = min;

        for (int i = 1; i < count; i++)
        {
            var p = data.Vertices[i].Position;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        var middle = (min + max) * 0.5f;
        float sphereRadius = (max - min).Length() * 0.5f + 1f;

        return new BoundingSphere(middle, sphereRadius);
    }

    private bool IsVisible(Camera camera) =>
        _islandSphere.Radius > 0f && camera.Frustum.Intersects(in _islandSphere);

    internal static Prepared Prepare(
        int groundHeight,
        Color color,
        Vector4 bounds,
        StageLoader? stage,
        bool collectBeachCells = true
    )
        => Prepare(groundHeight, color, bounds, stage, false, collectBeachCells, null);

    internal static Prepared PrepareIsland(
        int groundHeight,
        Color color,
        Vector4 bounds,
        StageLoader? stage,
        bool collectBeachCells = false
    )
        => Prepare(groundHeight, color, bounds, stage, true, collectBeachCells, null);

    private static Prepared Prepare(
        int groundHeight,
        Color color,
        Vector4 bounds,
        StageLoader? stage,
        bool child,
        bool collectBeachCells,
        EnvironmentMeshData.BeachCells? beachCells
    )
    {
        var prepared = new Prepared
        {
            LandBounds = bounds,
            OceanOnly = stage?.OceanOnly == true,
            GroundHeight = groundHeight,
            WaterY = stage?.WaterY,
            SourceStage = stage,
            Paint = stage?.SandMap is { Count: > 0 } sand ? sand : null,
            TransparentWater = stage?.WaterTransparency is > 0,
            BeachCells = collectBeachCells
                ? beachCells ?? (stage?.Beach == true ? new EnvironmentMeshData.BeachCells() : null)
                : null
        };

        if (!child && stage is { IslandCount: > 0 })
        {
            prepared.Regions = [.. Enumerable.Range(0, stage.IslandCount).Select(stage.IslandAt)];
            bounds = prepared.Regions[0];
            foreach (var region in prepared.Regions)
                prepared.Additional.Add(
                    Prepare(
                        groundHeight,
                        color,
                        region,
                        stage,
                        true,
                        collectBeachCells,
                        prepared.BeachCells
                    )
                );
        }

        var terrain = stage?.Terrain ?? new StageTerrain();
        var paint = prepared.Paint;
        prepared.Sculpted = terrain.Count != 0 || paint != null;
        var buildBase = child || stage is not { IslandCount: > 0 };
        var data = new List<PositionColorVertex>();

        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color tint)
        {
            data.Add(new(a, tint));
            data.Add(new(b, tint));
            data.Add(new(c, tint));
            data.Add(new(b, tint));
            data.Add(new(c, tint));
            data.Add(new(d, tint));
        }

        var waterY = prepared.WaterY;
        var beach = bounds != default && stage?.Beach == true && waterY.HasValue;
        prepared.Beach = beach;
        var hasTerrain = terrain.Count != 0 || paint != null;
        var hasFlatGround = !prepared.OceanOnly && (waterY is null || beach || hasTerrain || stage?.FlatIsland == true);
        var seabedFloor = waterY.HasValue
            ? (stage is null
                ? (beach ? StageBeach.FloorY(waterY.Value) : waterY.Value + 2000f)
                : stage.SeabedFloorYFor(waterY.Value))
            : (float?)null;
        var shore = new StageBeach(terrain, bounds, waterY ?? 600, stage?.BeachExtension ?? 0, stage?.BeachAngle ?? 0);
        prepared.WaterBounds = beach ? bounds + new Vector4(-1, -1, 1, 1) * shore.Width : bounds;
        prepared.WaterDepthBase = beach && waterY.HasValue && seabedFloor.HasValue
            ? MathF.Max(0f, seabedFloor.Value - waterY.Value)
            : 0f;
        var hasLake = false;

        if (buildBase && beach)
        {
            PositionColorVertex Land(Vector3 p) => new(p, paint == null ? color : color with { A = paint.PaintAlpha(p) });

            foreach (var (a, b, c) in shore.LandTriangles(stage, paint))
            {
                data.Add(Land(a));
                data.Add(Land(b));
                data.Add(Land(c));
                if (Math.Max(a.Y, Math.Max(b.Y, c.Y)) > waterY!.Value)
                    hasLake = true;
            }
        }
        else if (buildBase && hasFlatGround)

            foreach (var (a, b, c, d) in terrain.Quads(bounds, paint))
            {
                var shift = Vector3.UnitY * (groundHeight - 250);

                if (paint == null)
                    Quad(a + shift, b + shift, c + shift, d + shift, color);
                else
                {
                    PositionColorVertex Painted(Vector3 point) => new(point + shift, color with { A = paint.PaintAlpha(point) });
                    var vb = Painted(b);
                    var vc = Painted(c);
                    data.Add(Painted(a));
                    data.Add(vb);
                    data.Add(vc);
                    data.Add(vb);
                    data.Add(vc);
                    data.Add(Painted(d));
                }

                if (waterY is { } level && Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) + shift.Y > level)
                    hasLake = true;
            }

        prepared.LandTriangles = data.Count / 3;

        if (buildBase && beach)
        {
            var shores = stage!.IslandCount > 1
                ? Enumerable.Range(0, stage.IslandCount).Select(i => new StageBeach(
                        terrain,
                        stage.IslandAt(i),
                        waterY!.Value,
                        stage.BeachExtension,
                        stage.BeachAngle
                    )
                ).ToArray()
                : Array.Empty<StageBeach>();

            PositionColorVertex Shore(Vector3 p)
            {
                byte sand2 = shore.SandWeight(p);
                foreach (var other in shores)
                    sand2 = Math.Min(sand2, other.SandWeight(p));
                if (paint != null)
                    sand2 = paint.PaintAlpha(p, sand2);

                return new(p, color with { A = sand2 });
            }

            foreach (var (a, b, c, d) in shore.Quads(stage, seabedFloor))
            {
                var vb = Shore(b);
                var vc = Shore(c);
                var va = Shore(a);
                var vd = Shore(d);
                prepared.BeachCells?.Add(va, vb, vc, vd);
                data.Add(va);
                data.Add(vb);
                data.Add(vc);
                data.Add(vb);
                data.Add(vc);
                data.Add(vd);
            }
        }
        else if (buildBase && bounds != default && waterY is { } sea)
        {
            void Edge(Vector3 start, Vector3 end)
            {
                var count = Math.Clamp((int)MathF.Ceiling(Vector3.Distance(start, end) / 250), 1, 16000);
                var a = start;
                a.Y = terrain.SurfaceY(a.X, a.Z);

                for (int i = 1; i <= count; i++)
                {
                    var b2 = Vector3.Lerp(start, end, (float)i / count);
                    b2.Y = terrain.SurfaceY(b2.X, b2.Z);
                    float floor = seabedFloor ?? Math.Max(sea + 500, Math.Max(a.Y, b2.Y));
                    Quad(a, b2, a with { Y = floor }, b2 with { Y = floor }, new Color(0.76f, 0.53f, 0.28f, 1f));
                    a = b2;
                }
            }

            Vector3 sw = new(bounds.X, 0, bounds.Y), se = new(bounds.Z, 0, bounds.Y);
            Vector3 nw = new(bounds.X, 0, bounds.W), ne = new(bounds.Z, 0, bounds.W);
            Edge(sw, se);
            Edge(nw, ne);
            Edge(sw, nw);
            Edge(se, ne);
        }

        prepared.TriangleCount = data.Count / 3;
        List<Vector4>? oceanTiles = !child && waterY.HasValue
            ? OceanTiles.Build(stage!, beach ? shore.Width : 0).ToList()
            : null;

        if (!child && waterY is { } water && (bounds != default || prepared.OceanOnly))
        {
            const int far = 1000000;
            if (beach)
                bounds += new Vector4(-1, -1, 1, 1) * shore.Width;
            void Sea(float x, float z, float right, float top) =>
                Quad(new(x, water, z), new(right, water, z), new(x, water, top), new(right, water, top), color);

            if (prepared.Regions != null || prepared.OceanOnly)
            {
                foreach (var tile in oceanTiles!)
                    Sea(tile.X, tile.Y, tile.Z, tile.W);
            }
            else
            {
                Sea(-far, -far, bounds.X, far);
                Sea(bounds.Z, -far, far, far);
                Sea(bounds.X, -far, bounds.Z, bounds.Y);
                Sea(bounds.X, bounds.W, bounds.Z, far);
            }
        }

        var seaEnd = data.Count / 3;
        prepared.SeaTriangles = seaEnd - prepared.TriangleCount;

        if (!child && waterY is { } floorWater)
        {
            var seabedTint = new Color(1f, 1f, 1f, 1f);
            var floor = seabedFloor ?? floorWater + 2000f;
            foreach (var tile in oceanTiles!)
                Quad(
                    new(tile.X, floor, tile.Y),
                    new(tile.Z, floor, tile.Y),
                    new(tile.X, floor, tile.W),
                    new(tile.Z, floor, tile.W),
                    seabedTint
                );
        }

        prepared.SeabedTriangles = data.Count / 3 - seaEnd;
        prepared.HasLake = hasLake;
        prepared.Vertices = [.. data];

        return prepared;
    }

    ~Ground()
    {
        Dispose(false);
    }

    public void SubmitDraws(RenderQueue queue, Camera camera, Lighting? lighting, RenderPass pass)
    {
        if (pass.IsShadow)
            return;

        if (!Sculpted && !OceanOnly && Regions == null)
            queue.GroundHeight = _groundHeight;
        queue.AddImmediate(
            IsFlat
                ? SortKey.Create(RenderBucket.GroundPolys, SortKey.GroundPlane)
                : SortKey.Create(RenderBucket.Ground),
            this
        );
        if (_transparentWater)
            queue.AddImmediate(SortKey.Create(RenderBucket.Water), _waterElement);
    }

    private sealed class WaterElement(Ground ground) : IImmediateRenderElement
    {
        public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
            => ground.RenderWater(cb, camera, lighting);
    }

    private float WaterAlphaValue()
    {
        if (_stage?.WaterTransparency is not { } transparency)
            return 1f;

        return Math.Clamp(1f - transparency, 0.03f, 1f);
    }

    /// <summary>Binds everything a flat ground draw needs except its buffers.</summary>
    internal static void BindFlat(ICommandBuffer cb, Camera camera, Lighting? lighting, bool orthographic, bool polys)
    {
        var p = Effects.GroundFlatParameters;
        cb.SetPipeline(polys ? Effects.GroundFlatPolyPipeline : Effects.GroundFlatPipeline);
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.Orthographic.SetValue(cb, orthographic ? 1f : 0f);
        // See MeshPass.Write.
        p.DepthBias.SetValue(cb, 0.00005f);
        lighting?.SetShadowMapParameters(cb, Effects.GroundFlatShadowMapParameters);
    }

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var visible = IsVisible(camera);

        if (IsFlat)
        {
            if (!visible || _landTriangles == 0)
                return;

            BindFlat(cb, camera, lighting, camera is OrthoCamera, polys: false);
            cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
            cb.Draw(startVertex: 0, primitiveCount: _landTriangles);

            return;
        }

        if (_transparentWater)
        {
            RenderOpaqueTerrain(cb, camera, lighting);

            return;
        }

        var buffer = _vertexBuffer;
        var landTriangles = _landTriangles;
        var triangleCount = _triangleCount;
        var seaTriangles = _seaTriangles;
        var seabedTriangles = _seabedTriangles;
        var p = Effects.GroundParameters;

        cb.SetPipeline(Sculpted || _waterY.HasValue ? Effects.TerrainPipeline : Effects.GroundPipeline);
        cb.SetVertexBuffer(0, buffer, PositionColorVertex.Stride);
        p.WaterAlpha.SetValue(cb, 1f);
        p.BorderBounds.SetValue(cb, BorderBoundsValue);
        p.WaterDepthBase.SetValue(cb, WaterDepthBase);

        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        var ortho = camera is OrthoCamera ? 1f : 0f;
        var region = Regions?[0] ?? LandBounds;
        p.LandBounds.SetValue(cb, region);
        var soilStyle = SoilStyle;
        if (_paint != null || _beach || seabedTriangles > 0)
            p.SandColor.SetValue(cb, (_stage?.SandColor ?? StageLoader.DefaultSandColor).Snap(World.Snap));
        p.TerrainStyle.SetValue(cb, soilStyle, _waterY ?? 1000000, 0, ortho);

        // See Submesh.Render: the shader default (0.0005) is too large for this camera's depth
        // range and leaves the terrain lit almost everywhere. Pre-migration Ground set 0.00005 too.
        p.DepthBias.SetValue(cb, 0.00005f);

        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);

        if (_waterY is { } water)
        {
            if (_beach && visible)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -2, water, Sculpted ? 1 : 0, ortho);
            }

            if (_beach && visible && triangleCount > landTriangles)
                cb.Draw(startVertex: landTriangles * 3, primitiveCount: triangleCount - landTriangles);

            if (seabedTriangles > 0 && camera.Position.Y >= water)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -6, water, 0, ortho);
                cb.Draw(
                    startVertex: (triangleCount + seaTriangles) * 3,
                    primitiveCount: seabedTriangles
                );
            }

            float time = (System.Environment.TickCount64 % 62832) / 1000f;
            p.ShallowWater.SetValue(cb, (_stage?.ShallowWater ?? StageLoader.DefaultShallowWater).Snap(World.Snap));
            p.DeepWater.SetValue(cb, (_stage?.DeepWater ?? StageLoader.DefaultDeepWater).Snap(World.Snap));

            if (visible && (_beach || _hasLake) && triangleCount > 0)
            {
                p.LandBounds.SetValue(cb, _beach ? Vector4.Zero : region);
                p.TerrainStyle.SetValue(cb, 2, water, time, ortho);
                if (_beach && _hasLake)
                    cb.Draw(startVertex: 0, primitiveCount: triangleCount);
                else if (_beach)
                    cb.Draw(startVertex: landTriangles * 3, primitiveCount: triangleCount - landTriangles);
                else
                    cb.Draw(startVertex: 0, primitiveCount: landTriangles);
            }

            if (seaTriangles > 0)
            {
                p.LandBounds.SetValue(cb, WaterBounds);
                p.TerrainStyle.SetValue(cb, OceanOnly ? 4 : 3, water, time, ortho);
                cb.Draw(startVertex: triangleCount * 3, primitiveCount: seaTriangles);
            }

            if (_beach)
                p.LandBounds.SetValue(cb, Vector4.Zero);
            if (!Sculpted)
                cb.SetPipeline(Effects.GroundPipeline);
            p.TerrainStyle.SetValue(cb, soilStyle, water, 0, ortho);
        }

        // Flat land covers distant water without writing depth over coplanar roads.
        if (landTriangles > 0 && visible)
            cb.Draw(startVertex: 0, primitiveCount: landTriangles);
        foreach (var island in _additional)
            if (island.IsVisible(camera))
                island.Render(cb, camera, lighting);
    }

    private void RenderOpaqueTerrain(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var visible = IsVisible(camera);
        var buffer = _vertexBuffer;
        var landTriangles = _landTriangles;
        var triangleCount = _triangleCount;
        var seaTriangles = _seaTriangles;
        var seabedTriangles = _seabedTriangles;
        var p = Effects.GroundParameters;
        cb.SetPipeline(Effects.TerrainPipeline);
        cb.SetVertexBuffer(0, buffer, PositionColorVertex.Stride);
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.WaterAlpha.SetValue(cb, 1f);
        p.BorderBounds.SetValue(cb, BorderBoundsValue);
        var ortho = camera is OrthoCamera ? 1f : 0f;
        var region = Regions?[0] ?? LandBounds;
        p.LandBounds.SetValue(cb, region);
        var soilStyle = SoilStyle;
        if (_paint != null || _beach || seabedTriangles > 0)
            p.SandColor.SetValue(cb, (_stage?.SandColor ?? StageLoader.DefaultSandColor).Snap(World.Snap));
        p.DepthBias.SetValue(cb, 0.00005f);
        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);

        if (_waterY is { } water)
        {
            if (_beach && visible)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -2, water, Sculpted ? 1 : 0, ortho);
                if (triangleCount > landTriangles)
                    cb.Draw(startVertex: landTriangles * 3, primitiveCount: triangleCount - landTriangles);
            }

            if (seabedTriangles > 0)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -6, water, 0, ortho);
                cb.Draw(
                    startVertex: (triangleCount + seaTriangles) * 3,
                    primitiveCount: seabedTriangles
                );
            }

            p.LandBounds.SetValue(cb, region);
            p.TerrainStyle.SetValue(cb, soilStyle, water, 0, ortho);
        }

        if (landTriangles > 0 && visible)
            cb.Draw(startVertex: 0, primitiveCount: landTriangles);
        foreach (var island in _additional)
            if (island.IsVisible(camera))
                island.Render(cb, camera, lighting);
    }

    private void RenderWater(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (_waterY is not { } water || !_transparentWater)
            return;

        var visible = IsVisible(camera);
        var buffer = _vertexBuffer;
        var landTriangles = _landTriangles;
        var triangleCount = _triangleCount;
        var seaTriangles = _seaTriangles;
        var seabedTriangles = _seabedTriangles;
        var p = Effects.GroundParameters;
        cb.SetPipeline(Effects.TransparentTerrainPipeline);
        cb.SetVertexBuffer(0, buffer, PositionColorVertex.Stride);
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.WaterAlpha.SetValue(cb, WaterAlphaValue());
        var ortho = camera is OrthoCamera ? 1f : 0f;
        var region = Regions?[0] ?? LandBounds;
        p.BorderBounds.SetValue(cb, BorderBoundsValue);
        p.WaterDepthBase.SetValue(cb, WaterDepthBase);
        p.DepthBias.SetValue(cb, 0.00005f);
        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);
        float time = (System.Environment.TickCount64 % 62832) / 1000f;
        p.ShallowWater.SetValue(cb, (_stage?.ShallowWater ?? StageLoader.DefaultShallowWater).Snap(World.Snap));
        p.DeepWater.SetValue(cb, (_stage?.DeepWater ?? StageLoader.DefaultDeepWater).Snap(World.Snap));

        if (visible && (_beach || _hasLake) && triangleCount > 0)
        {
            p.LandBounds.SetValue(cb, _beach ? Vector4.Zero : region);
            p.TerrainStyle.SetValue(cb, 2, water, time, ortho);
            if (_beach && _hasLake)
                cb.Draw(startVertex: 0, primitiveCount: triangleCount);
            else if (_beach)
                cb.Draw(startVertex: landTriangles * 3, primitiveCount: triangleCount - landTriangles);
            else
                cb.Draw(startVertex: 0, primitiveCount: landTriangles);
        }

        if (seaTriangles > 0)
        {
            p.LandBounds.SetValue(cb, WaterBounds);
            p.TerrainStyle.SetValue(cb, OceanOnly ? 4 : 3, water, time, ortho);
            cb.Draw(startVertex: triangleCount * 3, primitiveCount: seaTriangles);
        }

        foreach (var island in _additional)
            if (island.IsVisible(camera))
                island.RenderWater(cb, camera, lighting);
    }

    private static void ReleaseUnmanagedResources()
    {
    }

    private void Dispose(bool disposing)
    {
        ReleaseUnmanagedResources();

        if (disposing)
        {
            _draped?.Dispose();
            _beachPolys?.Dispose();
            foreach (var island in _additional)
                island.Dispose();
            _vertexBuffer.Dispose();
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
