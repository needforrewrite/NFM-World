using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NFMWorldLibrary.Rad;
using TightPack;

namespace NFMWorldLibrary.Content;

/// <summary>
/// The key a time trial is ranked under: a hash of what the simulation reads from a stage or a
/// car, and nothing else.
/// </summary>
/// <remarks>
/// A content hash covers the whole radpack, so music, weather, paint, names and the serializer's own
/// layout all change it, and every such change split the stock leaderboards. This key is the
/// content with its cosmetic members reset (see <see cref="StageLoader.CosmeticMembers"/>), so it
/// moves only when a replay's physics could. A value that is not listed as cosmetic counts, which
/// is the safe direction: a missed cosmetic member splits a board, while a missed gameplay member
/// would let a ghost desync on a course it was not recorded on.
///
/// Bump <see cref="Version"/> only to deliberately invalidate every key.
/// </remarks>
public static class GameplayIdentity
{
    public const byte Version = 1;

    /// <summary>Serialized <see cref="Rad3d"/> members the simulation reads.</summary>
    internal static readonly string[] ModelGameplayMembers =
        [nameof(Rad3d.Stats), nameof(Rad3d.RechargedStats), nameof(Rad3d.Wheels), nameof(Rad3d.Boxes),
            nameof(Rad3d.CollisionMesh), nameof(Rad3d.CollisionHull)];

    /// <summary>Serialized <see cref="Rad3d"/> members that are looks only. Polys count through <see cref="Rad3d.MaxRadius"/>.</summary>
    internal static readonly string[] ModelCosmeticMembers =
        [nameof(Rad3d.Colors), nameof(Rad3d.Rims), nameof(Rad3d.Polys), nameof(Rad3d.CastsShadow),
            nameof(Rad3d.Atp), nameof(Rad3d.FileName), nameof(Rad3d.AtLines)];

    // Engine sound and labels.
    internal static readonly string[] StatsCosmeticMembers =
        [nameof(CarStats.Name), nameof(CarStats.Class), nameof(CarStats.Enginsignature)];

    internal static readonly string[] WheelCosmeticMembers = [nameof(Rad3dWheelDef.Polys), nameof(Rad3dWheelDef.Rims)];

    // Dust colour only; nothing in the simulation reads it.
    internal static readonly string[] BoxCosmeticMembers = [nameof(Rad3dBoxDef.Color)];

    // The mesh is part of the piece's own model key, and the pile parameters only generated it.
    internal static readonly string[] PlacementCosmeticMembers =
        [nameof(PiecePlacement.Object), nameof(PiecePlacement.PileSeed), nameof(PiecePlacement.PileWidth), nameof(PiecePlacement.PileHeight)];

    private static readonly Rad3d NoModel = Normalize(new Rad3d([], default, [], null, [], [], false, []));

    /// <summary>The key of a car, or of a stage piece's model.</summary>
    public static string Model(Rad3d rad)
    {
        var hash = Begin("model");
        AppendModel(hash, rad);

        return Finish(hash);
    }

    public static string Stage(StageLoader stage)
    {
        var hash = Begin("stage");
        AppendChunk(hash, TightPackSerializer.Serialize(stage.GameplayShell()));

        var models = new Dictionary<Rad3d, string>(ReferenceEqualityComparer.Instance);
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, stage.pieces.Count);
        hash.AppendData(count);

        foreach (var piece in stage.pieces)
        {
            var placement = piece with { Object = NoModel, PileSeed = 0, PileWidth = 0, PileHeight = 0 };
            AppendChunk(hash, TightPackSerializer.Serialize(placement));

            if (!models.TryGetValue(piece.Object, out var key))
                models[piece.Object] = key = Model(piece.Object);

            AppendChunk(hash, Encoding.ASCII.GetBytes(key));
        }

        return Finish(hash);
    }

    private static void AppendModel(IncrementalHash hash, Rad3d rad)
    {
        AppendChunk(hash, TightPackSerializer.Serialize(Normalize(rad)));

        // The polys are looks, but their furthest point sizes the collision bounds.
        Span<byte> radius = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(radius, rad.MaxRadius);
        hash.AppendData(radius);
    }

    internal static Rad3d Normalize(Rad3d rad) => new(
        [],
        NormalizeStats(rad.Stats),
        [.. rad.Wheels.Select(wheel => wheel with { Polys = null, Rims = null })],
        null,
        [.. rad.Boxes.Select(box => box with { Color = default })],
        [],
        false,
        [],
        "",
        rad.CollisionMesh,
        rad.CollisionHull,
        null,
        rad.RechargedStats is { } recharged ? NormalizeStats(recharged) : null
    );

    private static CarStats NormalizeStats(CarStats stats)
        => stats with { Name = "", Class = null, Enginsignature = 0 };

    private static IncrementalHash Begin(string kind)
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendChunk(hash, Encoding.ASCII.GetBytes("nfmw-gameplay-" + kind));
        hash.AppendData(new[] { Version });

        return hash;
    }

    // Length-prefixed so adjacent chunks cannot be re-split into a different sequence.
    private static void AppendChunk(IncrementalHash hash, ReadOnlySpan<byte> bytes)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static string Finish(IncrementalHash hash)
    {
        using (hash)
            return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
