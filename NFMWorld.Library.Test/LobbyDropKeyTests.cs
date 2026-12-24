using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Library.Test;

[TestClass]
public class LobbyDropKeyTests
{
    [TestMethod]
    [DataRow(null, "a,b")]
    [DataRow("", "a,b")]
    [DataRow("b", "b")]
    [DataRow("none", "none")]
    public void ResolveDropKeyIds_DefaultsToEveryGameMasterKey(string? listed, string expected)
    {
        var ids = GameOrchestrator.ResolveDropKeyIds(listed, "a=AAAA,b=BBBB");

        CollectionAssert.AreEquivalent(expected.Split(','), ids.ToArray());
    }
}
