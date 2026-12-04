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
    public void SpecialFixHoopCanBeSetAndClearedWithAnInlineComment()
    {
        var originalParts = BackendGameSparker.stage_parts;
        BackendGameSparker.stage_parts = [RadParser.ParseRad("", "nfmm/fixpoint")];

        try
        {
            var stage = StageLoader.FromLines("test", ["fix(10,12,34,250,90) // repair"]);
            using var text = new StringWriter();
            var writer = new StagePlacementWriter(text, false, false);
            writer.Write(stage.pieces[0] with { IsSpecial = true });
            var marked = text.ToString().TrimEnd();
            Assert.AreEqual("fix(10,12,34,250,90)s // repair", marked);
            var reloaded = StageLoader.FromLines("test", [marked]);
            Assert.IsTrue(reloaded.pieces[0].IsSpecial);

            text.GetStringBuilder().Clear();
            writer.Write(reloaded.pieces[0] with { IsSpecial = false });
            var cleared = text.ToString().TrimEnd();
            Assert.AreEqual("fix(10,12,34,250,90) // repair", cleared);
            Assert.IsFalse(StageLoader.FromLines("test", [cleared]).pieces[0].IsSpecial);
        }
        finally
        {
            BackendGameSparker.stage_parts = originalParts;
        }
    }

    [TestMethod]
    public void EditingOrClearingAiTagsKeepsThePlacementAndItsComment()
    {
        var originalParts = BackendGameSparker.stage_parts;
        BackendGameSparker.stage_parts = [RadParser.ParseRad("", "nfmm/road")];

        try
        {
            var stage = StageLoader.FromLines(
                "test",
                [
                    "fset(10,12,34,199.5,90)pt // inside line",
                    "set(10,52,34,90)pr",
                    "set(10,90,34,90)nfmw_SequenceStart",
                    "set(10,130,34,90)sequencestart"
                ]
            );
            using var text = new StringWriter();
            var writer = new StagePlacementWriter(text, false, false);
            writer.Write(stage.pieces[0] with { NodeKind = AiNodeKind.FixRoadStart });
            writer.Write(stage.pieces[1] with { NodeKind = null });
            writer.Write(stage.pieces[2]);
            writer.Write(stage.pieces[3]);

            var saved = text.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            CollectionAssert.AreEqual(new[]
            {
                "fset(10,12,34,199.5,90)po // inside line", "set(10,52,34,90)",
                "set(10,90,34,90)nfmw_SequenceStart", "set(10,130,34,90)sequencestart"
            }, saved);
            var reloaded = StageLoader.FromLines("test", saved);
            Assert.AreEqual(AiNodeKind.FixRoadStart, reloaded.pieces[0].NodeKind);
            Assert.AreEqual(stage.pieces[0].Position, reloaded.pieces[0].Position);
            Assert.IsNull(reloaded.pieces[1].NodeKind);
            Assert.AreEqual(AiNodeKind.SequenceStart, reloaded.pieces[2].NodeKind);
            Assert.IsNull(reloaded.pieces[3].NodeKind);
        }
        finally
        {
            BackendGameSparker.stage_parts = originalParts;
        }
    }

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
