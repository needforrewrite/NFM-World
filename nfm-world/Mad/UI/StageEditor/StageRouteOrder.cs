using NFMWorldLibrary;

namespace NFMWorld.UI;

/// <summary>The order computer drivers follow pieces in. Pieces are always passed in save order.</summary>
internal static class StageRouteOrder
{
    /// <summary>Pieces on a road to a fix hoop, which keep their own order and tags.</summary>
    internal static HashSet<int> RepairIds(IReadOnlyList<(int Id, PiecePlacement Placement)> pieces)
    {
        var ids = new HashSet<int>();

        for (var i = 0; i < pieces.Count; i++)
        {
            var (id, placement) = pieces[i];

            if (placement.Type == PiecePlacementType.FixHoop
                || placement.NodeKind is AiNodeKind.FixRoadStart or AiNodeKind
                .FixRoadEnd)
                ids.Add(id);

            if (placement.NodeKind != AiNodeKind.FixRoadStart)
                continue;

            var end = FindRepairEnd(pieces, i + 1);

            for (var j = i + 1; j <= end; j++)
                if (j == end || IsNode(pieces[j].Placement))
                    ids.Add(pieces[j].Id);

            // A start that never reaches a hoop marks only itself.
            if (end > i)
                i = end;
        }

        return ids;
    }

    /// <summary>The route the stage has now.</summary>
    internal static List<int> CurrentRoute(IReadOnlyList<(int Id, PiecePlacement Placement)> pieces)
    {
        var repair = RepairIds(pieces);

        return pieces.Where(piece => IsNode(piece.Placement) && !repair.Contains(piece.Id)).Select(piece => piece.Id).ToList();
    }

    internal static AiNodeKind InferKind(string partName)
    {
        var name = partName[(partName.LastIndexOf('/') + 1)..];
        bool Has(string word) => name.Contains(word, StringComparison.OrdinalIgnoreCase);

        return Has("turn") ? AiNodeKind.Turn : Has("halfpipe") ? AiNodeKind.Halfpipe : Has("ramp") ? AiNodeKind.Ramp : AiNodeKind
            .Road;
    }

    /// <summary>Puts <paramref name="order"/> first and clears the route tag of every piece left out of it.</summary>
    internal static List<(int Id, PiecePlacement Placement)> Apply(
        IReadOnlyList<(int Id, PiecePlacement Placement)> pieces,
        IReadOnlyList<int> order
    )
    {
        var repair = RepairIds(pieces);
        var placements = pieces.ToDictionary(piece => piece.Id, piece => piece.Placement);
        var ordered = order.Where(placements.ContainsKey).Distinct().ToList();
        var result = new List<(int, PiecePlacement)>(pieces.Count);

        foreach (var id in ordered)
        {
            var placement = placements[id];
            result.Add((id, placement.Type == PiecePlacementType.CollisionObject
                ? WithKind(placement, placement.NodeKind ?? InferKind(placement.Object.FileName))
                : placement));
        }

        var taken = ordered.ToHashSet();

        foreach (var (id, placement) in pieces)
        {
            if (taken.Contains(id))
                continue;
            var clear = !repair.Contains(id)
                        && placement.NodeKind is AiNodeKind.Road or AiNodeKind.Turn or AiNodeKind.Auto or AiNodeKind.Ramp
                            or AiNodeKind.Halfpipe or AiNodeKind.SequenceStart or AiNodeKind.SequenceEnd or AiNodeKind.FixRamp;
            result.Add((id, clear ? WithKind(placement, null) : placement));
        }

        return result;
    }

    private static int FindRepairEnd(IReadOnlyList<(int Id, PiecePlacement Placement)> pieces, int from)
    {
        for (var i = from; i < pieces.Count; i++)
        {
            var placement = pieces[i].Placement;

            if (placement.Type == PiecePlacementType.FixHoop || placement.NodeKind == AiNodeKind.FixRoadEnd)
                return i;

            if (placement.Type == PiecePlacementType.CheckPoint || placement.NodeKind == AiNodeKind.FixRoadStart)
                break;
        }

        return -1;
    }

    private static bool IsNode(PiecePlacement placement)
        => placement.Type == PiecePlacementType.CheckPoint
           || placement.NodeKind is not (null or AiNodeKind.Avoid or AiNodeKind.Reset);

    private static PiecePlacement WithKind(PiecePlacement placement, AiNodeKind? kind)
        => placement.NodeKind == kind ? placement : placement with { NodeKind = kind, LegacyModel = false };
}
