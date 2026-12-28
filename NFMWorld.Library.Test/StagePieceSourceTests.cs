using NFMWorld.UI;
using NFMWorldLibrary;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class StagePieceSourceTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => StockStageParts.Load();

    [TestMethod]
    public void EveryPieceFindsItsOwnLine()
    {
        string[] lines =
        [
            "name(Test)",
            "set(nfmm/road,100,200,0)",
            "// set(nfmm/road,100,200,0)",
            "set(nfmm/turn,100,200,90)",
            "ds:set(nfmm/road,300,400,0)",
            "pile(7,300,200,500,600)",
            "model(nfmm/road,700,0,800,0,0,0)",
            "fix(nfmm/fixpoint,900,1000,-700,0)"
        ];
        var pieces = StageLoader.FromLines("test", lines).pieces;
        var text = string.Join("\r\n", lines);

        CollectionAssert.AreEqual(
            new[] { 1, 3, 4, 5, 6, 7 },
            pieces.Select((_, index) => StagePieceSource.FindLine(text, pieces, index)).ToArray()
        );
        Assert.AreEqual(-1, StagePieceSource.FindLine("name(Test)", pieces, 0));
    }
}
