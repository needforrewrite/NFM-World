using System.Diagnostics;
using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;

namespace NFMWorld;

internal sealed class StageWeather(IGraphicsDevice graphicsDevice, BackendStage stage) : IImmediateRenderElement, IDisposable
{
    private const float RainFullSizeDepth = 1200f;
    private const float SnowFullSizeDepth = 600f;

    // Base fall speed plus a per-drop spread, in world units per second.
    private const float RainFallSpeed = 3600f;
    private const float RainFallSpeedVariance = 950f;
    private const float SplashDuration = 0.18f;
    private const float SplashRange = 4800f;
    private const int MaxSplashes = 128;
    private static readonly Vector3 RainDirection = new(0.23f, 1f, 0.1f);
    private static readonly Vector3 SnowDirection = new(0.32f, 1f, 0.15f);

    // Draw the farthest bands first wherever their fades overlap.
    private static readonly WeatherBand[] Bands =
    [
        new(
            fadeIn: new(13000, 18500),
            fadeOut: new(24500, 32000),
            halfHeight: 6000,
            opacity: 0.56f,
            rain: 2300,
            snow: 1500,
            seed: 8
        ),
        new(
            fadeIn: new(6500, 10000),
            fadeOut: new(13900, 18500),
            halfHeight: 4800,
            opacity: 0.67f,
            rain: 2000,
            snow: 1350,
            seed: 6
        ),
        new(
            fadeIn: new(2900, 4800),
            fadeOut: new(7600, 10500),
            halfHeight: 3700,
            opacity: 0.77f,
            rain: 1800,
            snow: 1250,
            seed: 4
        ),
        new(fadeIn: new(900, 2000), fadeOut: new(3900, 5400), halfHeight: 2600, opacity: 0.88f, rain: 1550, snow: 1100, seed: 2),
        new(fadeIn: new(0, 1), fadeOut: new(1600, 2400), halfHeight: 2400, opacity: 1f, rain: 1250, snow: 850, seed: 0)
    ];

    private static readonly Vector3[] HexagonCorners =
    [
        new(1f, 0f, 0f), new(0.5f, 0.866f, 0f), new(-0.5f, 0.866f, 0f),
        new(-1f, 0f, 0f), new(-0.5f, -0.866f, 0f), new(0.5f, -0.866f, 0f)
    ];

    private static readonly int VertexCapacity = Bands.Sum(
        band => band.Rain.Length * 6 + band.Snow.Length * (HexagonCorners.Length - 2) * 3
    )
                                                 + MaxSplashes * (HexagonCorners.Length * 6 + 9);

    private readonly record struct Particle(Vector3 Origin, float Size, float Speed);

    private sealed class WeatherBand(
        Vector2 fadeIn,
        Vector2 fadeOut,
        float halfHeight,
        float opacity,
        int rain,
        int snow,
        int seed)
    {
        public readonly Vector3 Extent = new(fadeOut.Y, halfHeight, fadeOut.Y);
        public readonly float StartDistanceSquared = fadeIn.X * fadeIn.X;
        public readonly float EndDistanceSquared = fadeOut.Y * fadeOut.Y;
        public readonly Particle[] Rain = CreateParticles(rain, new Vector3(fadeOut.Y, halfHeight, fadeOut.Y), seed);
        public readonly Particle[] Snow = CreateParticles(snow, new Vector3(fadeOut.Y, halfHeight, fadeOut.Y), seed + 1);

        public float Fade(float distance, float height) => opacity
                                                           * MathF.Min(1f, (distance - fadeIn.X) / (fadeIn.Y - fadeIn.X))
                                                           * MathF.Min(1f, (fadeOut.Y - distance) / (fadeOut.Y - fadeOut.X))
                                                           * MathF.Min(1f, (Extent.Y - MathF.Abs(height)) / 800f);
    }

    private readonly PositionColorVertex[] _vertices = new PositionColorVertex[VertexCapacity];
    private readonly WeatherCollision _rainCollision = new(stage, RainDirection);
    private readonly WeatherCollision _snowCollision = new(stage, SnowDirection);
    private readonly long _started = Stopwatch.GetTimestamp();
    private IBuffer? _vertexBuffer;
    private int _vertexCount;
    private int _splashCount;

    public void Render(ICommandBuffer cb, Camera camera, Lighting? lighting)
    {
        var view = camera.ViewMatrix;
        var eye = Vector3.TransformNormal(-view.Translation, Matrix.Transpose(view));
        var time = (float)Stopwatch.GetElapsedTime(_started).TotalSeconds;
        _vertexCount = 0;
        _splashCount = 0;

        var settings = stage.StageLoader;
        if (settings.RainEnabled)
            _rainCollision.Update();
        if (settings.SnowColor.HasValue)
            _snowCollision.Update();

        var rainColor = settings.RainColor ?? StageLoader.DefaultRainColor;

        foreach (var band in Bands)
        {
            if (settings.RainEnabled)
                AddParticles(camera, eye, time, band, rainColor, snow: false);
            if (settings.SnowColor is { } snowColor)
                AddParticles(camera, eye, time, band, snowColor, snow: true);
        }

        if (_vertexCount == 0)
            return;

        _vertexBuffer ??= graphicsDevice.CreateBuffer(
            new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, _vertices.Length * PositionColorVertex.Stride)
        );
        cb.UpdateBuffer(_vertexBuffer, MemoryMarshal.AsBytes(_vertices.AsSpan(0, _vertexCount)));
        cb.SetPipeline(Effects.ParticleDepthReadPipeline);
        cb.SetVertexBuffer(0, _vertexBuffer, PositionColorVertex.Stride);

        var parameters = Effects.ParticleParameters;
        parameters.World.SetValue(cb, Matrix.Identity);
        parameters.View.SetValue(cb, Matrix.Identity);
        parameters.Projection.SetValue(cb, camera.ProjectionMatrix);
        cb.Draw(startVertex: 0, primitiveCount: _vertexCount / 3);
    }

    public bool IsUnderCover(Vector3 position)
    {
        _rainCollision.Update();

        return _rainCollision.IsCovered(position);
    }

    private void AddParticles(Camera camera, Vector3 eye, float time, WeatherBand band, Vector3 tint, bool snow)
    {
        var view = camera.ViewMatrix;
        var perspective = camera is PerspectiveCamera;
        var extent = band.Extent;
        var direction = snow ? SnowDirection : RainDirection;
        var collision = snow ? _snowCollision : _rainCollision;
        var rainTail = Vector3.TransformNormal(-RainDirection, view);
        var rainSide = new Vector3(-rainTail.Y, rainTail.X, 0);
        rainSide = rainSide.LengthSquared() > 0.0001f ? Vector3.Normalize(rainSide) : Vector3.UnitX;
        Vector3 fogColor = World.Fog.Snap(World.Snap);
        var fogDistance = MathF.Max(1f, World.FadeFrom);
        var fogLogDensity = World.FogLogDensity;
        var groundOffset = World.Ground - eye.Y;
        var rainTravelScale = RainDirection.Length();
        var maximumRainScale = ParticleSizeScale(extent.X);

        foreach (var particle in snow ? band.Snow : band.Rain)
        {
            var speed = snow ? 130f + 120f * particle.Speed : RainFallSpeed + RainFallSpeedVariance * particle.Speed;
            var position = particle.Origin - eye + direction * (speed * time);
            if (snow)
                position.X += 55f * MathF.Sin(time * (1.3f + particle.Speed) + particle.Origin.Z);

            var offset = new Vector3(Wrap(position.X, extent.X), Wrap(position.Y, extent.Y), Wrap(position.Z, extent.Z));
            var heightAboveGround = groundOffset - offset.Y;
            var splashTravel = snow ? 0f : speed * SplashDuration;
            var rainLength = snow ? 0f : 60f + 75f * particle.Size;

            if (heightAboveGround <= -MathF.Max(splashTravel, rainLength * maximumRainScale))
                continue;

            var distanceSquared = offset.LengthSquared();
            var center = Vector3.TransformNormal(offset, view);
            var depth = -center.Z;
            var visible = distanceSquared > band.StartDistanceSquared
                          && distanceSquared < band.EndDistanceSquared
                          && IsVisible(camera, center, perspective);
            var splashSearchRange = SplashRange + splashTravel * rainTravelScale;
            var canSplash = !snow
                            && _splashCount < MaxSplashes
                            && heightAboveGround > -splashTravel
                            && distanceSquared < splashSearchRange * splashSearchRange;

            if (!visible && !canSplash)
                continue;

            var worldPosition = eye + offset;
            var surfaceDepth = worldPosition.Y - collision.SurfaceHeight(worldPosition, World.Ground, out var normal);
            var splashing = canSplash && surfaceDepth >= 0f && surfaceDepth < splashTravel;

            if ((!visible && !splashing) || (snow && surfaceDepth >= 0f))
                continue;

            var distance = MathF.Sqrt(distanceSquared);
            var fogSteps = Math.Clamp((distance - fogDistance * 0.5f) / (fogDistance * 0.5f), 0f, 16f);
            var fogVisibility = float.Exp2(fogSteps * fogLogDensity);
            var fogAlpha = MathF.Sqrt(fogVisibility);
            var particleTint = Vector3.Lerp(fogColor, tint, fogVisibility);

            if (splashing)
            {
                // Rewind the drop to contact so the splash stays fixed as it animates.
                var impact = offset - RainDirection * surfaceDepth;
                AddSplash(camera, band, impact, normal, particleTint, fogAlpha, surfaceDepth / splashTravel, particle.Size);
            }

            if (!visible)
                continue;

            var fade = band.Fade(distance, offset.Y) * fogAlpha * MathF.Min(1f, (depth - camera.Near) / 140f);
            var sizeScale = ParticleSizeScale(distance);

            if (snow)
            {
                var radius = (4f + 4f * particle.Size) * sizeScale;
                if (perspective)
                    radius *= MathF.Min(1f, depth / SnowFullSizeDepth);

                var spinRate = MathF.CopySign(0.5f + 1.7f * particle.Speed, particle.Size - 0.5f);
                var rotation = Matrix.CreateRotationZ(particle.Origin.X + spinRate * time);
                var flakeColor = new Color(particleTint, 0.85f * fade * MathF.Min(1f, heightAboveGround / 100f));
                var firstCorner = center + Vector3.Transform(HexagonCorners[0] * radius, rotation);
                var previousCorner = center + Vector3.Transform(HexagonCorners[1] * radius, rotation);

                for (var corner = 2; corner < HexagonCorners.Length; corner++)
                {
                    var nextCorner = center + Vector3.Transform(HexagonCorners[corner] * radius, rotation);
                    _vertices[_vertexCount++] = new(firstCorner, flakeColor);
                    _vertices[_vertexCount++] = new(previousCorner, flakeColor);
                    _vertices[_vertexCount++] = new(nextCorner, flakeColor);
                    previousCorner = nextCorner;
                }
            }
            else
            {
                if (perspective)
                    sizeScale *= MathF.Min(1f, depth / RainFullSizeDepth);

                var length = rainLength * sizeScale;
                var halfWidth = (1.25f + 1.75f * particle.Size) * sizeScale;
                var clippedLength = MathF.Max(0f, surfaceDepth + halfWidth);

                if (clippedLength >= length)
                    continue;

                // Constant-width bars with flat colour: the original game's rain was chunky, not a taper.
                var head = center + rainTail * clippedLength;
                var side = rainSide * halfWidth;
                var tail = center + rainTail * length;
                var color = new Color(particleTint, (0.22f + 0.13f * particle.Size) * fade);
                _vertices[_vertexCount++] = new(head - side, color);
                _vertices[_vertexCount++] = new(head + side, color);
                _vertices[_vertexCount++] = new(tail + side, color);
                _vertices[_vertexCount++] = new(head - side, color);
                _vertices[_vertexCount++] = new(tail + side, color);
                _vertices[_vertexCount++] = new(tail - side, color);
            }
        }
    }

    private void AddSplash(
        Camera camera,
        WeatherBand band,
        Vector3 impact,
        Vector3 normal,
        Vector3 tint,
        float fogAlpha,
        float progress,
        float particleSize
    )
    {
        var distanceSquared = impact.LengthSquared();

        if (distanceSquared >= SplashRange * SplashRange
            || distanceSquared >= band.EndDistanceSquared
            || distanceSquared <= band.StartDistanceSquared
            || MathF.Abs(impact.Y) >= band.Extent.Y)
            return;

        var view = camera.ViewMatrix;
        var perspective = camera is PerspectiveCamera;
        var center = Vector3.TransformNormal(impact + normal * 1.5f, view);

        if (!IsVisible(camera, center, perspective))
            return;

        var distance = MathF.Sqrt(distanceSquared);
        var sizeScale = perspective ? MathF.Min(1f, -center.Z / 950f) : 1f;
        var radius = (5f + 22f * progress) * (0.8f + 0.4f * particleSize) * sizeScale;
        var innerRadius = radius * (0.65f + 0.2f * progress);
        var fade = band.Fade(distance, impact.Y)
                   * fogAlpha
                   * (1f - progress)
                   * MathF.Min(1f, (SplashRange - distance) / 1100f);
        var color = new Color(tint, 0.7f * fade);
        var tangent = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) > 0.9f ? Vector3.UnitZ : Vector3.UnitY));
        var right = Vector3.TransformNormal(tangent, view);
        var forward = Vector3.TransformNormal(Vector3.Cross(normal, tangent), view);
        var previous = right * HexagonCorners[^1].X + forward * HexagonCorners[^1].Y;

        foreach (var corner in HexagonCorners)
        {
            var next = right * corner.X + forward * corner.Y;
            var outerA = center + previous * radius;
            var innerA = center + previous * innerRadius;
            var outerB = center + next * radius;
            var innerB = center + next * innerRadius;
            _vertices[_vertexCount++] = new(outerA, color);
            _vertices[_vertexCount++] = new(outerB, color);
            _vertices[_vertexCount++] = new(innerA, color);
            _vertices[_vertexCount++] = new(innerA, color);
            _vertices[_vertexCount++] = new(outerB, color);
            _vertices[_vertexCount++] = new(innerB, color);
            previous = next;
        }

        var sprayLift = Vector3.TransformNormal(normal, view) * (48f * progress * (1f - progress) * sizeScale);
        var fleckSize = (2.5f - 1.5f * progress) * sizeScale;

        for (var i = 0; i < HexagonCorners.Length; i += 2)
        {
            var corner = HexagonCorners[i];
            var fleck = center + sprayLift + (right * corner.X + forward * corner.Y) * (radius * 0.75f);
            _vertices[_vertexCount++] = new(fleck + new Vector3(-fleckSize, 0f, 0f), color);
            _vertices[_vertexCount++] = new(fleck + new Vector3(fleckSize, 0f, 0f), color);
            _vertices[_vertexCount++] = new(fleck + new Vector3(0f, fleckSize, 0f), color);
        }

        _splashCount++;
    }

    private static bool IsVisible(Camera camera, Vector3 center, bool perspective)
    {
        var depth = -center.Z;

        return depth > camera.Near
               && depth < camera.Far
               && (!perspective
                   || (MathF.Abs(center.X * camera.ProjectionMatrix.M11) <= depth * 1.4f
                       && MathF.Abs(center.Y * camera.ProjectionMatrix.M22) <= depth * 1.4f));
    }

    private static float ParticleSizeScale(float distance) => MathF.Pow(MathF.Max(1f, distance / 2100f), 0.72f);

    private static float Wrap(float value, float extent) => value - 2f * extent * MathF.Floor((value + extent) / (2f * extent));

    private static Particle[] CreateParticles(int count, Vector3 extent, int seed)
    {
        var random = new Random(seed);
        var particles = new Particle[count];

        for (var i = 0; i < particles.Length; i++)
        {
            var origin = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * (2f * extent);
            particles[i] = new Particle(origin, random.NextSingle(), random.NextSingle());
        }

        return particles;
    }

    public void Dispose() => _vertexBuffer?.Dispose();
}
