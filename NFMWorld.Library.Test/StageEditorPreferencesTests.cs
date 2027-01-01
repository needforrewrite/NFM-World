using NFMWorld.PhysicsFS;
using NFMWorld.UI;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageEditorPreferencesTests
{
    [TestMethod]
    public void FavoritesReloadAndAMissingOrBrokenFileMeansNone()
    {
        var root = Directory.CreateTempSubdirectory("nfmw-stage-editor-");

        try
        {
            var fs = new VirtualFS();
            fs.MountWriteDestination(root.FullName);

            var preferences = StageEditorPreferences.Load(fs);
            Assert.IsEmpty(preferences.FavoriteParts);

            preferences.Toggle("nfmm/road");
            preferences.Toggle("nfmm/turn");
            preferences.Toggle("NFMM/Road");
            Assert.IsFalse(preferences.SkipMusicFolderWarning);
            preferences.SkipMusicFolderWarning = true;
            preferences.Save(fs);

            var reloaded = StageEditorPreferences.Load(fs);
            Assert.IsTrue(reloaded.SkipMusicFolderWarning);
            CollectionAssert.AreEqual(new[] { "nfmm/turn" }, reloaded.FavoriteParts);
            Assert.IsTrue(reloaded.IsFavorite("nfmm/TURN"));

            fs.WriteAllBytesAtomic("data/cfg/stage-editor.json", "{ broken"u8.ToArray());
            Assert.IsEmpty(StageEditorPreferences.Load(fs).FavoriteParts);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
