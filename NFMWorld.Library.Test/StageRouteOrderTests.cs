using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Rad;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageRouteOrderTests
{
    private static (int, PiecePlacement) Piece(int id, string part, AiNodeKind? kind = null, PiecePlacementType type = default)
        => (id, new PiecePlacement(type, RadParser.ParseRad("", "nfmm/" + part), default, default, kind));

    [TestMethod]
    public void OrderedPiecesComeFirstAndLeftOverRoadsLoseTheirTag()
    {
        (int Id, PiecePlacement Placement)[] pieces =
        [
            Piece(1, "road", AiNodeKind.Road),
            Piece(2, "nturn"),
            Piece(3, "checkpoint", type: PiecePlacementType.CheckPoint),
            Piece(4, "ramp30"),
            Piece(5, "halfpipe"),
            Piece(6, "road", AiNodeKind.Avoid)
        ];

        var result = StageRouteOrder.Apply(pieces, [3, 4, 2, 5]);

        CollectionAssert.AreEqual(new[] { 3, 4, 2, 5, 1, 6 }, result.Select(piece => piece.Id).ToArray());
        CollectionAssert.AreEqual(
            new AiNodeKind?[] { null, AiNodeKind.Ramp, AiNodeKind.Turn, AiNodeKind.Halfpipe, null, AiNodeKind.Avoid },
            result.Select(piece => piece.Placement.NodeKind).ToArray()
            );
        CollectionAssert.AreEqual(new[] { 3, 4, 2, 5 }, StageRouteOrder.CurrentRoute(result));
    }

    [TestMethod]
    public void RoadToAFixHoopKeepsItsOrderAndTags()
    {
        (int Id, PiecePlacement Placement)[] pieces =
        [
            Piece(1, "checkpoint", type: PiecePlacementType.CheckPoint),
            Piece(2, "road", AiNodeKind.FixRoadStart),
            Piece(3, "road", AiNodeKind.Road),
            Piece(4, "fixpoint", type: PiecePlacementType.FixHoop),
            Piece(5, "road", AiNodeKind.Road)
        ];

        CollectionAssert.AreEquivalent(new[] { 2, 3, 4 }, StageRouteOrder.RepairIds(pieces).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 5 }, StageRouteOrder.CurrentRoute(pieces));

        var result = StageRouteOrder.Apply(pieces, [5, 1]);

        CollectionAssert.AreEqual(new[] { 5, 1, 2, 3, 4 }, result.Select(piece => piece.Id).ToArray());
        Assert.AreEqual(AiNodeKind.FixRoadStart, result[2].Placement.NodeKind);
        Assert.AreEqual(AiNodeKind.Road, result[3].Placement.NodeKind);
    }
}
