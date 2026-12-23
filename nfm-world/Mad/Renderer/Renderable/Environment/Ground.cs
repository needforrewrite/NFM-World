using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;

namespace NFMWorld;

public class Ground : Transform, IRenderable, IImmediateRenderElement, IDisposable
{
    internal sealed class Prepared
    {
        internal Vector4 LandBounds;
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

    internal bool Sculpted { get; }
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
                painted: _paint != null
            ) : null;
            _beachPolys?.Dispose();
            _beachPolys = _beachCells?.Drape(mesh) is { } shore
                ? new GroundPolys(_graphicsDevice, shore, terrainWater: _waterY, beach: true) : null;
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
            : new GroundPolys(_graphicsDevice, draped, terrainWater: _waterY ?? 1000000, painted: _paint != null);
        _beachPolys = beach is null
            ? null
            : new GroundPolys(_graphicsDevice, beach, terrainWater: _waterY, beach: true);
        _polySource = source;
    }

    internal GroundPolys? BeachPolys => _beachPolys;
    private readonly int _landTriangles;
    private readonly bool _hasLake;
    private readonly bool _beach;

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
        foreach (var child in data.Additional)
            _additional.Add(new Ground(graphicsDevice, child, _stage));
    }

    internal static Prepared Prepare(
        int groundHeight,
        Color color,
        Vector4 bounds,
        StageLoader? stage,
        bool collectBeachCells = true
    )
        => Prepare(groundHeight, color, bounds, stage, false, collectBeachCells, null);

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
            prepared.Regions = Enumerable.Range(0, stage.IslandCount).Select(stage.IslandAt).ToArray();
            bounds = prepared.Regions[0];
            foreach (var region in prepared.Regions.Skip(1))
                prepared.Additional.Add(
                    Prepare(
                        groundHeight,
                        color,
                        region,
                        stage,
                        true,
                        collectBeachCells,
                        prepared
                            .BeachCells
                    )
                );
        }

        var terrain = stage?.Terrain ?? new StageTerrain();
        var paint = prepared.Paint;
        prepared.Sculpted = terrain.Count != 0 || paint != null;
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
        var seabedFloor = waterY.HasValue
            ? (beach ? StageBeach.FloorY(waterY.Value) : waterY.Value + 2000f)
            : (float?)null;
        var shore = new StageBeach(terrain, bounds, waterY ?? 600, stage?.BeachExtension ?? 0, stage?.BeachAngle ?? 0);
        var hasLake = false;

        if (beach)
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
        else if (!prepared.OceanOnly)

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

        if (beach)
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
                byte sand = shore.SandWeight(p);
                foreach (var other in shores)
                    sand = Math.Min(sand, other.SandWeight(p));
                if (paint != null)
                    sand = paint.PaintAlpha(p, sand);

                return new(p, color with { A = sand });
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
        else if (bounds != default && waterY is { } sea)
        {
            void Edge(Vector3 start, Vector3 end)
            {
                var count = Math.Clamp((int)MathF.Ceiling(Vector3.Distance(start, end) / 250), 1, 16000);
                var a = start;
                a.Y = terrain.SurfaceY(a.X, a.Z);

                for (int i = 1; i <= count; i++)
                {
                    var b = Vector3.Lerp(start, end, (float)i / count);
                    b.Y = terrain.SurfaceY(b.X, b.Z);
                    float floor = seabedFloor ?? Math.Max(sea + 500, Math.Max(a.Y, b.Y));
                    Quad(a, b, a with { Y = floor }, b with { Y = floor }, new Color(0.76f, 0.53f, 0.28f, 1f));
                    a = b;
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
        prepared.Vertices = data.ToArray();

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
        queue.AddImmediate(SortKey.Create(RenderBucket.Ground), this);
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

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (_transparentWater)
        {
            RenderOpaqueTerrain(cb, camera, lighting);

            return;
        }

        var p = Effects.GroundParameters;

        cb.SetPipeline(Sculpted || _waterY.HasValue ? Effects.TerrainPipeline : Effects.GroundPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        p.WaterAlpha.SetValue(cb, 1f);

        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        var ortho = camera is OrthoCamera ? 1f : 0f;
        var region = Regions?[0] ?? LandBounds;
        p.LandBounds.SetValue(cb, region);
        int soilStyle = _paint != null ? -4 : Sculpted ? 1 : 0;
        if (_paint != null || _beach || _seabedTriangles > 0)
            p.SandColor.SetValue(cb, (_stage?.SandColor ?? StageLoader.DefaultSandColor).Snap(World.Snap));
        p.TerrainStyle.SetValue(cb, soilStyle, _waterY ?? 1000000, 0, ortho);

        // See Submesh.Render: the shader default (0.0005) is too large for this camera's depth
        // range and leaves the terrain lit almost everywhere. Pre-migration Ground set 0.00005 too.
        p.DepthBias.SetValue(cb, 0.00005f);

        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);

        if (_waterY is { } water)
        {
            if (_beach)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -2, water, Sculpted ? 1 : 0, ortho);
            }

            if (_triangleCount > _landTriangles)
                cb.Draw(startVertex: _landTriangles * 3, primitiveCount: _triangleCount - _landTriangles);

            if (_seabedTriangles > 0)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -2, water, 0, ortho);
                cb.Draw(
                    startVertex: (_triangleCount + _seaTriangles) * 3,
                    primitiveCount: _seabedTriangles
                );
            }

            float time = (System.Environment.TickCount64 % 62832) / 1000f;
            p.ShallowWater.SetValue(cb, (_stage?.ShallowWater ?? StageLoader.DefaultShallowWater).Snap(World.Snap));
            p.DeepWater.SetValue(cb, (_stage?.DeepWater ?? StageLoader.DefaultDeepWater).Snap(World.Snap));

            if (_beach)
            {
                p.TerrainStyle.SetValue(cb, 2, water, time, ortho);
                cb.Draw(startVertex: _landTriangles * 3, primitiveCount: _triangleCount - _landTriangles);
            }

            if (_hasLake)
            {
                p.TerrainStyle.SetValue(cb, 2, water, time, ortho);
                cb.Draw(startVertex: 0, primitiveCount: _landTriangles);
            }

            if (_seaTriangles > 0)
            {
                p.LandBounds.SetValue(cb, region);
                p.TerrainStyle.SetValue(cb, OceanOnly ? 4 : 3, water, time, ortho);
                cb.Draw(startVertex: _triangleCount * 3, primitiveCount: _seaTriangles);
            }

            if (_beach)
                p.LandBounds.SetValue(cb, Vector4.Zero);
            if (!Sculpted)
                cb.SetPipeline(Effects.GroundPipeline);
            p.TerrainStyle.SetValue(cb, soilStyle, water, 0, ortho);
        }

        // Flat land covers distant water without writing depth over coplanar roads.
        if (_landTriangles > 0)
            cb.Draw(startVertex: 0, primitiveCount: _landTriangles);
        foreach (var island in _additional)
            island.Render(cb, camera, lighting);
    }

    private void RenderOpaqueTerrain(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var p = Effects.GroundParameters;
        cb.SetPipeline(Effects.TerrainPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.WaterAlpha.SetValue(cb, 1f);
        var ortho = camera is OrthoCamera ? 1f : 0f;
        var region = Regions?[0] ?? LandBounds;
        p.LandBounds.SetValue(cb, region);
        int soilStyle = _paint != null ? -4 : Sculpted ? 1 : 0;
        if (_paint != null || _beach || _seabedTriangles > 0)
            p.SandColor.SetValue(cb, (_stage?.SandColor ?? StageLoader.DefaultSandColor).Snap(World.Snap));
        p.DepthBias.SetValue(cb, 0.00005f);
        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);

        if (_waterY is { } water)
        {
            if (_beach)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -2, water, Sculpted ? 1 : 0, ortho);
                if (_triangleCount > _landTriangles)
                    cb.Draw(startVertex: _landTriangles * 3, primitiveCount: _triangleCount - _landTriangles);
            }

            if (_seabedTriangles > 0)
            {
                p.LandBounds.SetValue(cb, Vector4.Zero);
                p.TerrainStyle.SetValue(cb, -2, water, 0, ortho);
                cb.Draw(
                    startVertex: (_triangleCount + _seaTriangles) * 3,
                    primitiveCount: _seabedTriangles
                );
            }

            p.LandBounds.SetValue(cb, region);
            p.TerrainStyle.SetValue(cb, soilStyle, water, 0, ortho);
        }

        if (_landTriangles > 0)
            cb.Draw(startVertex: 0, primitiveCount: _landTriangles);
        foreach (var island in _additional)
            island.Render(cb, camera, lighting);
    }

    private void RenderWater(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        if (_waterY is not { } water || !_transparentWater)
            return;

        var p = Effects.GroundParameters;
        cb.SetPipeline(Effects.TransparentTerrainPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);
        p.WorldView.SetValue(cb, camera.ViewMatrix);
        p.WorldViewProj.SetValue(cb, camera.ViewMatrix * camera.ProjectionMatrix);
        p.FogColor.SetValue(cb, World.Fog.Snap(World.Snap));
        p.FogDistance.SetValue(cb, World.FadeFrom);
        p.FogLogDensity.SetValue(cb, World.FogLogDensity);
        p.Tint.SetValue(cb, World.GroundPulseTint);
        p.WaterAlpha.SetValue(cb, WaterAlphaValue());
        var ortho = camera is OrthoCamera ? 1f : 0f;
        var region = Regions?[0] ?? LandBounds;
        p.DepthBias.SetValue(cb, 0.00005f);
        lighting?.SetShadowMapParameters(cb, Effects.GroundShadowMapParameters);
        float time = (System.Environment.TickCount64 % 62832) / 1000f;
        p.ShallowWater.SetValue(cb, (_stage?.ShallowWater ?? StageLoader.DefaultShallowWater).Snap(World.Snap));
        p.DeepWater.SetValue(cb, (_stage?.DeepWater ?? StageLoader.DefaultDeepWater).Snap(World.Snap));

        if (_beach && _triangleCount > _landTriangles)
        {
            p.LandBounds.SetValue(cb, Vector4.Zero);
            p.TerrainStyle.SetValue(cb, 2, water, time, ortho);
            cb.Draw(startVertex: _landTriangles * 3, primitiveCount: _triangleCount - _landTriangles);
        }

        if (_hasLake)
        {
            p.LandBounds.SetValue(cb, _beach ? Vector4.Zero : region);
            p.TerrainStyle.SetValue(cb, 2, water, time, ortho);
            cb.Draw(startVertex: 0, primitiveCount: _landTriangles);
        }

        if (_seaTriangles > 0)
        {
            p.LandBounds.SetValue(cb, region);
            p.TerrainStyle.SetValue(cb, OceanOnly ? 4 : 3, water, time, ortho);
            cb.Draw(startVertex: _triangleCount * 3, primitiveCount: _seaTriangles);
        }

        foreach (var island in _additional)
            island.RenderWater(cb, camera, lighting);
    }

    private void ReleaseUnmanagedResources()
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
