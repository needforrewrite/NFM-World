using NFMWorld.UI;
using NFMWorldLibrary;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageSourceMergeTests
{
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
}
