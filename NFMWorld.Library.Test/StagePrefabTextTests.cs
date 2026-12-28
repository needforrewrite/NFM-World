using NFMWorld.UI;
using NFMWorldLibrary;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class StagePrefabTextTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => StockStageParts.Load();

    [TestMethod]
    public void PiecesRoundTrip()
    {
        var pieces = StageLoader.FromLines(
            "test",
            [
                "set(nfmm/road,100,200,90)",
                "chk(nfmm/checkpoint,-300,400,0)",
                "fix(nfmm/fixpoint,500,600,-700,90)s",
                "set(nfmm/turn,700,-800,45)pt",
                "maxr(3,5000,0)"
            ]
        ).pieces.Where(piece => !piece.IsWall).ToArray();

        var read = StagePrefabText.Read(StagePrefabText.Write(pieces));

        Assert.HasCount(4, read);

        for (var i = 0; i < read.Length; i++)
        {
            Assert.AreEqual(pieces[i].Type, read[i].Type);
            Assert.AreSame(pieces[i].Object, read[i].Object);
            Assert.AreEqual(pieces[i].Position, read[i].Position);
            Assert.AreEqual(pieces[i].Rotation, read[i].Rotation);
            Assert.AreEqual(pieces[i].NodeKind, read[i].NodeKind);
            Assert.AreEqual(pieces[i].IsSpecial, read[i].IsSpecial);
        }

        Assert.AreEqual(AiNodeKind.Turn, read[3].NodeKind);
        Assert.IsTrue(read[2].IsSpecial);
    }
}
