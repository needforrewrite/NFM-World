using System.Buffers;
using System.Globalization;
using NFMWorld.UI;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageSourceMergeTests
{
    [TestMethod]
    public void UpdatingStagePrefabReplacesItsPreviousColors()
    {
        const string baseline = "name(Test)\n";
        const string original = "#editor_prefab(blue,nfmm%2Framp,9393930000FF)";
        const string updated = "#editor_prefab(blue,nfmm%2Framp,9393930011FF)";
        var saved = StageSourceMerge.Apply(baseline, baseline, baseline + original + "\n");
        StringAssert.Contains(saved, original);
        var edited = StageSourceMerge.Apply(saved, baseline + original + "\n", baseline + updated + "\n");
        Assert.IsFalse(edited.Contains(original));
        Assert.AreEqual(1, edited.Split('\n').Count(line => line.Trim() == updated));
    }

    [TestMethod]
    public void SpeedColorsRoundTripThroughEditorAndRadpack()
    {
        static StageLoader Load(string source) => StageLoader.FromLines("test", source.Split('\n'));
        const string baseline = "snap(-3,-3,-3)\n";
        const string enabled = baseline + "speedcolors()\n";
        Assert.IsFalse(Load(baseline).SpeedColors);
        Assert.IsFalse(Load(enabled + "speedcolors(false)").SpeedColors);
        var merged = StageSourceMerge.Apply(baseline, baseline, enabled);
        var stage = Load(merged);
        Assert.IsTrue(stage.SpeedColors);
        Assert.IsFalse(Load(StageSourceMerge.Apply(merged, enabled, baseline)).SpeedColors);

        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(new RadpackStage
        {
            Metadata = new RadpackMetadata { Name = "test", CreationDate = default, Type = RadpackType.Track },
            Stage = stage
        }, buffer);
        var packed = ((RadpackStage)RadpackSerializer.Deserialize(buffer.WrittenSpan)).Stage;
        Assert.IsTrue(packed.SpeedColors);
        Assert.IsTrue(Load(StageCode.Reconstruct(packed).Text).SpeedColors);
    }

    [TestMethod]
    public void SpeedColorsKeepPaintedFacesDistinctThroughRadpack()
    {
        var mesh = new Rad3d(
            [
                new Rad3dPoly { Color = new(255, 0, 0) },
                new Rad3dPoly { Color = new(255, 128, 0) }
            ],
            false,
            "nfmm/fixpoint"
        );
        var stage = StageLoader.FromLines(
            "test",
            ["speedcolors()", "fix(41,0,0,0,0) @paint=FF0000FF8000", "fix(41,1,0,0,0)"],
            (_, _) => mesh
        );
        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(new RadpackStage
        {
            Metadata = new RadpackMetadata { Name = "test", CreationDate = default, Type = RadpackType.Track },
            Stage = stage
        }, buffer);
        var packed = ((RadpackStage)RadpackSerializer.Deserialize(buffer.WrittenSpan)).Stage;
        var faces = packed.pieces[0].Object.Polys;
        Assert.AreEqual(faces[1].Color, faces[0].Color);
        Assert.AreEqual(PolyType.PaintedFlat, faces[0].PolyType);
        Assert.AreEqual(PolyType.Flat, faces[1].PolyType);
        Assert.AreEqual(PolyType.Flat, packed.pieces[1].Object.Polys[0].PolyType);
        Assert.AreSame(mesh, stage.pieces[0].Object.WithStagePaint(null));
    }

    [TestMethod]
    public void PiecePaintRoundTripsWithoutChangingSharedModel()
    {
        var mesh = new Rad3d([new Rad3dPoly { Color = new(147, 147, 147) }], false, "road");
        const string source = "set(10,0,0,0)pr @paint=939393FF0000\nset(10,5,0,0)p @paint=9393930000FF\nset(10,9,0,0)";
        StageLoader Load(string text) => StageLoader.FromLines("test", text.Split('\n'), (_, _) => mesh);
        var stage = Load(source);
        using var output = new StringWriter();
        var writer = new StagePlacementWriter(output, false, false);
        foreach (var piece in stage.pieces)
            writer.Write(piece);
        StringAssert.Contains(output.ToString(), ")pr @paint=939393FF0000");
        var loaded = Load(output.ToString());
        Assert.AreEqual(255, (int)loaded.pieces[0].Object.Polys[0].Color.R);
        Assert.AreEqual(255, (int)loaded.pieces[1].Object.Polys[0].Color.B);
        Assert.AreSame(mesh, loaded.pieces[2].Object);
        Assert.AreSame(mesh, loaded.pieces[0].Object.WithStagePaint(null));
        Assert.AreEqual(147, (int)mesh.Polys[0].Color.R);
    }

    [TestMethod]
    [DataRow("set(10,0,0,0)pr @nodetail", 147)]
    [DataRow("set(10,0,0,0)pr @nodetail @paint=939393FF0000", 255)]
    [DataRow("set(10,0,0,0)pr @paint=939393FF0000 @nodetail", 255)]
    [DataRow("chk(10,0,0,0) @nodetail", 147)]
    [DataRow("fix(10,0,0,0,0)s @nodetail", 147)]
    public void HiddenDetailRoundTripsWithoutChangingSharedModel(string source, int red)
    {
        var mesh = RadParser.ParseRad(
            """
            <p>
            c(147,147,147)
            p(0,0,0)
            p(100,0,0)
            p(100,0,100)
            </p>
            <p>
            c(9,9,9)
            detail()
            p(0,0,0)
            p(50,0,0)
            p(50,0,50)
            </p>
            """,
            "road"
        );
        StageLoader Load(string text) => StageLoader.FromLines("test", text.Split('\n'), (_, _) => mesh);

        var text = source + "\nset(10,9,0,0)";

        for (var pass = 0; pass < 2; pass++)
        {
            var stage = Load(text);
            var hidden = stage.pieces[0].Object;
            Assert.AreEqual(red, (int)hidden.Polys.Single().Color.R);
            Assert.AreSame(mesh, stage.pieces[1].Object);
            Assert.HasCount(2, hidden.WithDetail(true).Polys);
            Assert.AreEqual(hidden.StagePaint, hidden.WithDetail(true).StagePaint);
            Assert.IsTrue(hidden.WithStagePaint(null).DetailHidden);
            Assert.AreEqual(source.Contains(")pr") ? AiNodeKind.Ramp : stage.pieces[0].NodeKind, stage.pieces[0].NodeKind);
            Assert.AreEqual(source.Contains(")s"), stage.pieces[0].IsSpecial);

            using var output = new StringWriter();
            var writer = new StagePlacementWriter(output, false, false);
            foreach (var piece in stage.pieces)
                writer.Write(piece);
            text = output.ToString();
            Assert.AreEqual(1, text.Split("@nodetail").Length - 1);
        }

        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(new RadpackStage
        {
            Metadata = new RadpackMetadata { Name = "test", CreationDate = default, Type = RadpackType.Track },
            Stage = Load(text)
        }, buffer);
        var packed = ((RadpackStage)RadpackSerializer.Deserialize(buffer.WrittenSpan)).Stage;
        Assert.HasCount(1, packed.pieces[0].Object.Polys);
        Assert.HasCount(2, packed.pieces[1].Object.Polys);
    }

    [TestMethod]
    public void HidingDetailKeepsEveryStockPartsSize()
    {
        StockStageParts.Load();
        var tagged = BackendGameSparker.StageRads.Select(StockStageParts.Read).Where(part => part.HasDetail()).ToArray();

        Assert.IsNotEmpty(tagged);
        foreach (var part in tagged)
            Assert.AreEqual(part.MaxRadius, part.WithDetail(false).MaxRadius, part.FileName);
    }

    [TestMethod]
    public void BorderModelRoundTripsAcrossAllWallRows()
    {
        const string rows = "maxl(1,-9000,0)\nmaxr(1,12000,0)\nmaxb(1,-5000,0)\nmaxt(1,7000,0)";
        var custom = "wallmodel(test/fence)\n" + rows;
        var source = StageSourceMerge.Apply(rows, rows, custom);
        var mesh = new Rad3d([], false, "test/fence");
        var stage = StageLoader.FromLines("test", source.Split('\n'), (id, _) => id == mesh.FileName ? mesh : null);
        Assert.AreEqual(4, stage.pieces.Count);
        Assert.IsTrue(stage.pieces.All(piece => piece.IsWall && piece.Object == mesh));
        var (text, models) = StageCode.Reconstruct(stage);
        var loaded = StageLoader.FromLines("test", text.Split('\n'), (id, _) => models.GetValueOrDefault(id));
        Assert.AreSame(mesh, loaded.BorderModel);
        Assert.IsFalse(StageSourceMerge.Apply(source, custom, rows).Contains("wallmodel("));
    }

    [TestMethod]
    public void FlatIslandUsesWallPositionsAndCanBeRemoved()
    {
        const string walls = "maxl(1,-9000,0)\nmaxr(1,12000,0)\nmaxb(1,-5000,0)\nmaxt(1,7000,0)";
        var mesh = new Rad3d([], false, "nfmm/thewall");
        StageLoader Load(string source) => StageLoader.FromLines("test", source.Split('\n'), (_, _) => mesh);
        Assert.AreEqual(default, Load(walls).LandBounds());
        var island = StageSourceMerge.Apply(walls, walls, "scenery(island)\n" + walls);
        var stage = Load(island);
        Assert.AreEqual(new System.Numerics.Vector4(-9000, -5000, 12000, 7000), stage.LandBounds());
        var automatic = Load("scenery(island)");
        Assert.IsFalse(automatic.OutsideIsland(0, 0));
        Assert.IsTrue(automatic.OutsideIsland(11000, 0));
        Assert.IsFalse(Load(StageSourceMerge.Apply(island, island, walls)).FlatIsland);
    }

    [TestMethod]
    [DataRow("chk(test/trigger,20,30,45)r // gate", false)]
    [DataRow("fchk(test/trigger,20,30,-123.25,45) // gate", false)]
    [DataRow("swapRotY()\nreverseChkY()\nchk(test/trigger,20,30,-123,45) // gate", false)]
    [DataRow("fix(test/trigger,20,30,-123,45)s // hoop", true)]
    public void EditedTriggerBoundsSurviveStageSourceAndRadpack(string source, bool special)
    {
        var mesh = new Rad3d([], false, "test/trigger");
        var original = StageLoader.FromLines("test", source.Split('\n'), (_, _) => mesh);
        Assert.IsNull(original.pieces[0].TriggerBounds);
        var bounds = new StageTriggerBounds(2500.5f, 600, 400, 100, -500.5f, 150);
        var placement = original.pieces[0];
        var saved = StageSourceMerge.Apply(source, Layout(placement), Layout(placement with { TriggerBounds = bounds }));
        var loaded = StageLoader.FromLines("test", saved.Split('\n'), (_, _) => mesh);
        Assert.AreEqual(bounds, loaded.pieces[0].TriggerBounds);
        Assert.AreEqual(placement.Position, loaded.pieces[0].Position);
        Assert.AreEqual(placement.Rotation, loaded.pieces[0].Rotation);
        Assert.AreEqual(placement.TextSource!.Value.Suffix, loaded.pieces[0].TextSource!.Value.Suffix);
        Assert.AreEqual(special, loaded.pieces[0].IsSpecial);
        Assert.AreNotEqual(GameplayIdentity.Stage(original), GameplayIdentity.Stage(loaded));

        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(new RadpackStage
        {
            Metadata = new RadpackMetadata { Name = "test", CreationDate = default, Type = RadpackType.Track },
            Stage = loaded
        }, buffer);
        var packed = ((RadpackStage)RadpackSerializer.Deserialize(buffer.WrittenSpan)).Stage;
        Assert.AreEqual(bounds, packed.pieces[0].TriggerBounds);
        Assert.AreEqual(GameplayIdentity.Stage(loaded), GameplayIdentity.Stage(packed));

        var (text, models) = StageCode.Reconstruct(packed);
        var reconstructed = StageLoader.FromLines("test", text.Split('\n'), (name, _) => models.GetValueOrDefault(name));
        Assert.AreEqual(bounds, reconstructed.pieces[0].TriggerBounds);

        string Layout(PiecePlacement piece)
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            if (original.SwapYAndRotation)
                writer.WriteLine("swapRotY()");
            if (original.ReverseCheckpointY)
                writer.WriteLine("reverseChkY()");
            new StagePlacementWriter(writer, original.SwapYAndRotation, original.ReverseCheckpointY).Write(piece);

            return writer.ToString();
        }
    }

    [TestMethod]
    [DataRow("// name(Example)\r\nnlaps(3)\r\n", "name(Race| Again)\r\n// name(Example)\r\nnlaps(3)\r\n", "Race, Again")]
    [DataRow("ds:?name( ) // comment\nnlaps(3)", "ds:?name(Race| Again) // comment\nnlaps(3)", "Race, Again")]
    [DataRow("?name(Original)\nnlaps(3)\n", "?name(Original)\nnlaps(3)\n", "Original")]
    public void PublicationNameFillsMissingStageName(string source, string expectedSource, string expectedName)
    {
        var namedSource = StageSourceMerge.WithDefaultName(source, "Race, Again");

        Assert.AreEqual(expectedSource, namedSource);
        Assert.AreEqual(expectedName, StageLoader.FromLines("test", namedSource.Split('\n')).Name);
    }

    [TestMethod]
    public void MusicEditPreservesImplicitDefaultsAndOriginalDirectives()
    {
        var source = "// Stage notes\r\nname(Test)\r\n?clouds(1)\r\nds:distfog(7346)\r\n"
                     + "texture(17,23,56,42)\r\ngrip(1.0001234)\r\nfutureProperty(a,b)\r\n"
                     + "soundtrack(user,old.ogg)\r\n";
        var baseline = "name(Test)\npolys(false)\nclouds(false)\nfadefrom(7346)\n"
                       + "texture(17,23,56,42)\ngrip(1)\nsoundtrack(user,old.ogg)\n";
        var edit = baseline.Replace("old.ogg", "new.ogg", StringComparison.Ordinal);

        var saved = StageSourceMerge.Apply(source, baseline, edit);

        Assert.AreEqual(source.Replace("old.ogg", "new.ogg", StringComparison.Ordinal), saved);
        var loaded = StageLoader.FromLines("test", saved.Split('\n'));
        Assert.IsTrue(loaded.DrawPolys);
        Assert.IsTrue(loaded.DrawClouds);
        Assert.AreEqual(1.0001234f, loaded.Physics.Grip);
        Assert.AreEqual("user/new.ogg", loaded.musicPath);
    }

    [TestMethod]
    public void GeometryEditPreservesUnchangedSettingsAndEmbeddedModelData()
    {
        var source = "ds:distfog(7500)\npolys(120,124,134)\n?stars()\n"
                     + "amodel2(custom/arch,1)\n//- model-data\n"
                     + "set(custom/arch,0,0,0)\nmaxr(3,2000,0)";
        var baseline = "fadefrom(7500)\npolys(120,124,134)\nstars()\n"
                       + "#editor_ungrouped\nset(custom/arch,0,0,0)\nmaxr(3,2000,0)\n";
        var moved = baseline.Replace("arch,0,0,0)", "arch,9,0,0)", StringComparison.Ordinal);

        var saved = StageSourceMerge.Apply(source, baseline, moved);

        Assert.AreEqual(
            source.Replace(
                "set(custom/arch,0,0,0)",
                "#editor_ungrouped\nset(custom/arch,9,0,0)",
                StringComparison.Ordinal
            ),
            saved
        );
        Assert.AreEqual(saved, StageSourceMerge.Apply(saved, moved, moved));
    }

    [TestMethod]
    public void SettingsCanBeAddedAndRemovedAcrossSuccessiveSaves()
    {
        var source = "?disableArrow()\r\nset(10,0,0,0)\r\n";
        var baseline = "polys(100,100,100)\nnoarrow()\n#editor_ungrouped\nset(10,0,0,0)\n";
        var edit = "polys(false)\n#editor_ungrouped\nset(10,0,0,0)\n";
        var saved = StageSourceMerge.Apply(source, baseline, edit);
        Assert.AreEqual("polys(false)\r\nset(10,0,0,0)\r\n", saved);

        var restored = "polys(100,100,100)\n#editor_ungrouped\nset(10,0,0,0)\n";
        Assert.AreEqual("polys(100,100,100)\r\nset(10,0,0,0)\r\n", StageSourceMerge.Apply(saved, edit, restored));
    }

    [TestMethod]
    public void GroundSettingsKeepTheExplicitPolysOverride()
    {
        const string source = "ground(20,30,40)\npolys(70,80,90)\nset(10,0,0,0)\n";
        const string withTexture = "ground(20,30,40)\ntexture(170,180,190,25)\npolys(70,80,90)\nset(10,0,0,0)\n";
        Assert.AreEqual(withTexture, StageSourceMerge.Apply(source, source, withTexture));

        const string textureLast = "ground(20,30,40)\npolys(70,80,90)\ntexture(170,180,190,25)\nset(10,0,0,0)\n";
        var recoloured = withTexture.Replace("polys(70,80,90)", "polys(10,20,30)", StringComparison.Ordinal);
        Assert.AreEqual(recoloured, StageSourceMerge.Apply(textureLast, withTexture, recoloured));
    }

    [TestMethod]
    public void NewDeathZoneIsInsertedIntoExistingSource()
    {
        const string source = "name(Test)\nset(10,0,0,0)\n";
        const string baseline = "name(Test)\n#editor_ungrouped\nset(10,0,0,0)\n";
        const string edited = "name(Test)\ndeathzone(0,250,0,600,600,25,30,1,24)\n#editor_ungrouped\nset(10,0,0,0)\n";

        var saved = StageSourceMerge.Apply(source, baseline, edited);

        Assert.AreEqual("name(Test)\ndeathzone(0,250,0,600,600,25,30,1,24)\nset(10,0,0,0)\n", saved);

        var loaded = StageLoader.FromLines("test", saved.Split('\n'));
        Assert.AreEqual(1, loaded.DeathZones.Count);
        Assert.AreEqual(600, loaded.DeathZones[0].Radius);
    }

    [TestMethod]
    public void CampSpots_ParseWriteAndMerge()
    {
        const string source = "name(Test)\nset(10,0,0,0)\n";
        const string baseline = "name(Test)\n#editor_ungrouped\nset(10,0,0,0)\n";
        const string line = "campspot(boss,4,-12700,14000,-31000,1050,10488)";
        var saved = StageSourceMerge.Apply(source, baseline, baseline.Replace("#editor", line + "\n#editor"));
        var loaded = StageLoader.FromLines("test", saved.Split('\n'));

        Assert.AreEqual(new CampSpot("boss", 4, -12700, 14000, -31000, 1050, 10488), loaded.CampSpots.Single());
        using var written = new StringWriter();
        StageCode.WriteCampSpots(written, loaded.CampSpots);
        Assert.AreEqual(line, written.ToString().Trim());
    }

    [TestMethod]
    [DataRow("campspot(boss,4,1,2,3,4)")]
    [DataRow("campspot(,4,1,2,3,4,5)")]
    [DataRow("campspot(boss,x,1,2,3,4,5)")]
    [DataRow("campspot(boss,4,1,2,3,4,5")]
    public void MalformedCampSpots_AreIgnored(string line)
        => Assert.AreEqual(0, StageLoader.FromLines("test", [line]).CampSpots.Count);
}
