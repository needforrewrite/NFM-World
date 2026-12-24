using NFMWorldLibrary;
using NFMWorldLibrary.Util;

namespace NFMWorld;

internal static class StageThumbnailCamera
{
    private readonly record struct Surface(Vector3 Center, Vector3 Along, float Radius, bool Road);

    public static (Vector3 Eye, Vector3 Target) Choose(StageLoader stage, int seed)
    {
        var surfaces = new List<Surface>();
        var scenery = new List<Vector3>();
        var markers = new List<Vector3>();

        foreach (var piece in stage.pieces)
        {
            if (piece.IsWall || piece.Object is not { Polys.Length: > 0 } model)
                continue;

            var position = (Vector3)piece.Position;

            if (piece.Type is PiecePlacementType.CheckPoint or PiecePlacementType.FixHoop)
            {
                markers.Add(position);

                continue;
            }

            scenery.Add(position);

            if (piece.Type != PiecePlacementType.CollisionObject)
                continue;

            var rotation = Matrix.CreateFromEuler((Euler)piece.Rotation);
            var along = Vector3.TransformNormal(Vector3.UnitZ, rotation);
            along.Y = 0;
            along = along.LengthSquared() > 0.01f ? Vector3.Normalize(along) : Vector3.UnitZ;

            var bestArea = 0f;
            var center = position;

            foreach (var polygon in model.Polys)
            {
                if (MathF.Abs(Vector3.TransformNormal(polygon.Normal, rotation).Y) < 0.7f)
                    continue;

                var area = 0f;
                var triangles = polygon.Triangles.AsSpan();

                for (var i = 0; i + 2 < triangles.Length; i += 3)
                {
                    var a = polygon.Points[triangles[i]];
                    var b = polygon.Points[triangles[i + 1]];
                    var c = polygon.Points[triangles[i + 2]];
                    area += Vector3.Cross(b - a, c - a).Length() / 2;
                }

                if (area > bestArea)
                {
                    bestArea = area;
                    center = position + Vector3.TransformNormal(polygon.Centroid * piece.Scale, rotation);
                }
            }

            var road = piece.NodeKind is AiNodeKind.Road or AiNodeKind.Turn or AiNodeKind.Ramp;
            if (bestArea * piece.Scale * piece.Scale >= 120_000 || road)
                surfaces.Add(new Surface(center, along, model.MaxRadius * piece.Scale, road));
        }

        if (surfaces.Count == 0)
        {
            var center = scenery.Count == 0 ? Vector3.Zero : scenery[scenery.Count / 2];

            return (center + new Vector3(1800, -1350, -2300), center);
        }

        var random = new System.Random(seed);
        var candidates = surfaces.ToArray();
        random.Shuffle(candidates.AsSpan());
        var best = (Eye: Vector3.Zero, Target: Vector3.Zero);
        var bestScore = float.NegativeInfinity;

        foreach (var surface in candidates.AsSpan(0, Math.Min(candidates.Length, 20)))
        {
            var distance = Math.Clamp(surface.Radius * 0.9f, 2100, 3600);
            var angle = (random.NextSingle() - 0.5f) * 0.45f;
            var along = Vector3.TransformNormal(surface.Along, Matrix.CreateRotationY(angle));

            for (var direction = -1; direction <= 1; direction += 2)

            for (var shoulder = -1; shoulder <= 1; shoulder += 2)
            {
                var forward = along * direction;
                var side = Vector3.Cross(forward, Vector3.UnitY) * shoulder;
                var eye = surface.Center - forward * distance + side * (0.82f * distance)
                          - Vector3.UnitY * (0.64f * distance);
                var target = surface.Center + forward * (0.55f * distance);
                var score = ScoreView(eye, target, distance, scenery, markers)
                            + (surface.Road ? 0.3f : 0f)
                            + random.NextSingle() * 0.2f;

                if (score > bestScore)
                {
                    best = (eye, target);
                    bestScore = score;
                }
            }
        }

        return best;
    }

    private static float ScoreView(Vector3 eye, Vector3 target, float distance, List<Vector3> scenery, List<Vector3> markers)
    {
        var forward = Vector3.Normalize(new Vector3(target.X - eye.X, 0, target.Z - eye.Z));
        var right = Vector3.Cross(forward, Vector3.UnitY);
        var detail = 0f;

        foreach (var position in scenery)
        {
            var offset = position - eye;
            var depth = Vector3.Dot(offset, forward) / distance;
            if (depth is > 0.6f and < 3.8f
                && MathF.Abs(Vector3.Dot(offset, right)) < depth * distance * 0.65f)
                detail += 1 / (1 + depth);
        }

        var obstruction = 0f;

        foreach (var marker in markers)
        {
            var offset = marker - eye;
            var depth = Vector3.Dot(offset, forward) / distance;
            if (depth is > 0 and < 2.4f
                && MathF.Abs(Vector3.Dot(offset, right)) < depth * distance * 0.65f + 600f)
                obstruction = MathF.Max(obstruction, (2.4f - depth) * 3);
        }

        return MathF.Min(detail, 3.5f) - obstruction;
    }
}
