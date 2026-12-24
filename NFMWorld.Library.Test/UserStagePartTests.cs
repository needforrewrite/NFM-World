using NFMWorldLibrary;

namespace NFMWorld.Library.Test;

[TestClass, DoNotParallelize]
public class UserStagePartTests
{
    [TestMethod]
    public void RefreshFindsSceneryCreatedAfterStartup()
    {
        var previous = BackendGameSparker.user_stage_parts;
        var root = Directory.CreateTempSubdirectory("nfmw-parts-");

        try
        {
            var directory = root.CreateSubdirectory("data/models/user/stage");
            TheVFS.VFS.MountDirectory(root.FullName);
            BackendGameSparker.ReloadUserStageParts();
            var name = Guid.NewGuid().ToString("N");
            var file = Path.Combine(directory.FullName, name + ".rad");
            File.WriteAllText(file, "<p>\nc(1,2,3)\np(0,0,0)\np(0,0,10)\np(10,0,0)\n</p>");
            BackendGameSparker.ReloadUserStageParts();
            var part = BackendGameSparker.user_stage_parts.Single(p => p.FileName == "user/" + name);
            Assert.AreEqual(1, part.Polys.Length);
            File.Delete(file);
            BackendGameSparker.ReloadUserStageParts();
            Assert.IsFalse(BackendGameSparker.user_stage_parts.Any(p => p.FileName == part.FileName));
        }
        finally
        {
            BackendGameSparker.user_stage_parts = previous;
            root.Delete(true);
        }
    }
}
