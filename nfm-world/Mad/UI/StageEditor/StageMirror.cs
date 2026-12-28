using System.Numerics;
using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.UI;

/// <summary>Mirrors stage pieces across a line. Models cannot be flipped, so a turned part stands in for its reflection.</summary>
internal static class StageMirror
{
    private const float Grid = 4;
    private const float GoodScore = 0.95f;

    internal readonly record struct Match(Rad3d Part, int QuarterTurns);

    /// <summary>The part and quarter turn that look most like <paramref name="part"/> reflected in X.</summary>
    internal static Match Find(Rad3d part, IEnumerable<Rad3d> library)
    {
        var source = part.PaintSource ?? part;
        var target = Points(source, mirrored: true, 0);
        var (ownScore, turns) = BestTurn(target, source);
        var best = source;
        var score = ownScore;

        if (ownScore < GoodScore)

            foreach (var candidate in library)
            {
                var model = candidate.PaintSource ?? candidate;

                if (ReferenceEquals(model, source) || model.Polys.Length != source.Polys.Length)
                    continue;
                var (candidateScore, candidateTurns) = BestTurn(target, model);

                if (candidateScore <= ownScore + 0.02f || candidateScore <= score)
                    continue;
                (best, score, turns) = (model, candidateScore, candidateTurns);
            }

        return new Match(
            ReferenceEquals(best, source) ? part : best.WithStagePaint(part.StagePaint).WithDetail(!part.DetailHidden),
            turns
        );
    }

    internal static PiecePlacement Reflect(PiecePlacement piece, bool x, bool z, Vector2 origin, Match match)
    {
        if (!x && !z)
            return piece;

        if (x && z)
        {
            var pivot = new Vector3d((Fixed64)origin.X, piece.Position.Y, (Fixed64)origin.Y);
            var turned = PieceGizmo.Rotate(piece, pivot, GizmoAxis.RotY, 180, group: true);

            return piece.Type == PiecePlacementType.Pile ? piece with { Position = turned.Position } : turned;
        }

        var position = x
            ? new Vector3d((Fixed64)(2 * origin.X) - piece.Position.X, piece.Position.Y, piece.Position.Z)
            : new Vector3d(piece.Position.X, piece.Position.Y, (Fixed64)(2 * origin.Y) - piece.Position.Z);

        // A pile line stores no rotation.
        if (piece.Type == PiecePlacementType.Pile)
            return piece with { Position = position };

        var turns = match.QuarterTurns + (x ? 0 : 2);
        var mirror = Matrix4x4.CreateScale(x ? -1 : 1, 1, x ? 1 : -1);
        var rotation = piece.Rotation;
        var legacy = piece.LegacyModel;

        if (rotation.Pitch.Degrees == 0 && rotation.Roll.Degrees == 0)
            rotation.Yaw = f64AngleSingle.FromDegrees((turns * 90 - rotation.Yaw.Degrees) % 360);
        else
        {
            rotation = PieceGizmo.FromMatrix(
                Turn(turns) * mirror * Matrix4x4.CreateFromEuler((Euler)rotation) * mirror
            );
            legacy = false;
        }

        var bounds = piece.TriggerBounds;

        if (piece.CustomTriggerBounds is { } custom)
        {
            var offset = Vector3.TransformNormal(custom.Offset, mirror * Turn(-turns));
            bounds = custom with
            {
                Width = turns % 2 == 0 ? custom.Width : custom.Depth,
                Depth = turns % 2 == 0 ? custom.Depth : custom.Width,
                OffsetX = offset.X,
                OffsetZ = offset.Z
            };
        }

        return piece with
        {
            Object = match.Part,
            Position = position,
            Rotation = rotation,
            LegacyModel = legacy,
            TriggerBounds = bounds,
            // A kept numeric id would write the old part.
            TextSource = ReferenceEquals(match.Part, piece.Object) ? piece.TextSource : null
        };
    }

    /// <summary>Whether two pieces cover each other, including a turn that leaves a symmetric part unchanged.</summary>
    internal static bool Coincides(PiecePlacement a, PiecePlacement b)
    {
        var gap = a.Position - b.Position;

        if (!ReferenceEquals(a.Object, b.Object)
            || Math.Abs((double)gap.X) > 1
            || Math.Abs((double)gap.Y) > 1
            || Math.Abs((double)gap.Z) > 1)
            return false;

        if (a.Type == PiecePlacementType.Pile)
            return true;

        static bool Same(Fixed64 left, Fixed64 right)
            => Math.Abs(Math.IEEERemainder((double)(left - right), 360)) < 0.01;

        if (!Same(a.Rotation.Pitch.Degrees, b.Rotation.Pitch.Degrees) || !Same(a.Rotation.Roll.Degrees, b.Rotation.Roll.Degrees))
            return false;
        if (Same(a.Rotation.Yaw.Degrees, b.Rotation.Yaw.Degrees))
            return true;

        var turn = (double)(a.Rotation.Yaw.Degrees - b.Rotation.Yaw.Degrees) / 90;

        if (a.Rotation.Pitch.Degrees != 0 || a.Rotation.Roll.Degrees != 0 || Math.Abs(turn - Math.Round(turn)) > 0.0001)
            return false;

        var model = a.Object.PaintSource ?? a.Object;

        return Score(Points(model, mirrored: false, 0), model, (int)Math.Round(turn)) >= GoodScore;
    }

    private static Matrix4x4 Turn(int quarterTurns) => Matrix4x4.CreateRotationY(-quarterTurns * MathF.PI / 2);

    private static (float Score, int Turns) BestTurn(HashSet<(int, int, int)> target, Rad3d candidate)
    {
        var best = (Score: -1f, Turns: 0);

        for (var turns = 0; turns < 4; turns++)
        {
            var score = Score(target, candidate, turns);
            if (score > best.Score)
                best = (score, turns);
        }

        return best;
    }

    private static float Score(HashSet<(int, int, int)> target, Rad3d candidate, int turns)
        => target.Count == 0 ? 1 : (float)Points(candidate, mirrored: false, turns).Count(target.Contains) / target.Count;

    private static HashSet<(int, int, int)> Points(Rad3d model, bool mirrored, int turns)
    {
        static int Snap(float value) => (int)MathF.Round(value / Grid, MidpointRounding.AwayFromZero);

        var points = new HashSet<(int, int, int)>();

        foreach (var poly in model.Polys)

        foreach (var point in poly.Points)
        {
            var x = Snap(mirrored ? -point.X : point.X);
            var z = Snap(point.Z);
            for (var i = turns & 3; i > 0; i--)
                (x, z) = (-z, x);
            points.Add((x, Snap(point.Y), z));
        }

        return points;
    }
}
