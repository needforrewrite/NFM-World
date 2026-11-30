using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class StagePlacementWriterTests
{
    [TestMethod]
    public void FreePlacedModelsKeepAllRotationAxesWhenWritten()
    {
        var originalParts = BackendGameSparker.stage_parts;
        BackendGameSparker.stage_parts = [RadParser.ParseRad("", "nfmm/road")];

        try
        {
            var stage = StageLoader.FromLines("custom", ["model(10,120,30,-15,25,90,-35)"]);
            var piece = stage.pieces[0];
            using var text = new StringWriter();
            new StagePlacementWriter(text, false, false).Write(piece);
            var reloaded = StageLoader.FromLines("custom", text.ToString().Split('\n')).pieces[0];

            Assert.AreEqual(piece.Position, reloaded.Position);
            Assert.AreEqual(piece.Rotation, reloaded.Rotation);
        }
        finally
        {
            BackendGameSparker.stage_parts = originalParts;
        }
    }

    [TestMethod]
    public void EditedLegacyPlacementsKeepIdsAndTagsThroughSaveAndPackaging()
    {
        var originalParts = BackendGameSparker.stage_parts;
        BackendGameSparker.stage_parts = [
            RadParser.ParseRad("", "nfmm/road"),
            RadParser.ParseRad("", "nfmm/checkpoint"),
            RadParser.ParseRad("", "nfmm/fixpoint")
        ];

        try
        {
            string[] legacy = [
                "set(10,10,20,90)pt",
                "set(10,11,20,90)p",
                "modeloffset(30)",
                "swapRotY()",
                "reverseChkY()",
                "set(30,12,20,200,90)pr",
                "set(30,13,20,200,90)po",
                "fset(30,14,20,199.5,-90)ph",
                "chk(31,15,20,200,90)r",
                "fix(32,16,20,-2000,90)s"
            ];
            var stage = StageLoader.FromLines("legacy", legacy);
            var moved = stage.pieces[0];
            moved = moved with { Position = new(40, moved.Position.Y, 50) };
            stage.pieces[0] = moved;

            using var writer = new StringWriter();
            writer.WriteLine("swapRotY()");
            writer.WriteLine("reverseChkY()");
            var placementWriter = new StagePlacementWriter(writer, stage.SwapYAndRotation, stage.ReverseCheckpointY);
            foreach (var piece in stage.pieces)
                placementWriter.Write(piece);

            var savedLines = writer.ToString().Split(Environment.NewLine);
            CollectionAssert.Contains(savedLines, "set(10,40,50,250,90)pt");
            CollectionAssert.Contains(savedLines, "set(10,11,20,250,90)p");
            foreach (var originalLine in legacy.Skip(5))
                CollectionAssert.Contains(savedLines, originalLine);

            var snapshot = StageLoader.FromLines("legacy", savedLines);
            var published = (RadpackStage)RadpackSerializer.Deserialize(StockCatalog.PackageStage("legacy", snapshot));
            Assert.AreEqual(stage.pieces.Count, published.Stage.pieces.Count);

            for (int i = 0; i < stage.pieces.Count; i++)
            {
                var expected = stage.pieces[i];
                var actual = published.Stage.pieces[i];
                Assert.AreEqual(expected.Object.FileName, actual.Object.FileName);
                Assert.AreEqual(expected.Position, actual.Position);
                Assert.AreEqual(expected.Rotation, actual.Rotation);
                Assert.AreEqual(expected.NodeKind, actual.NodeKind);
                Assert.AreEqual(expected.IsSpecial, actual.IsSpecial);
            }

            Assert.AreEqual(AiNodeKind.Turn, published.Stage.pieces[0].NodeKind);
            Assert.IsTrue(published.Stage.pieces[^1].IsSpecial);
        }
        finally
        {
            BackendGameSparker.stage_parts = originalParts;
        }
    }
}
