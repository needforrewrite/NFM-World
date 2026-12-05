using NFMWorldLibrary.Content;

namespace NFMWorld.Library.Test;

[TestClass]
public class TimeTrialIdentityTests
{
    [TestMethod]
    [DataRow("tiki", 3529, "tiki", 3529, true)]
    [DataRow("tiki", 3529, "TIKI", 3529, true)]
    [DataRow("tiki", 3529, "other", 3529, false)]
    [DataRow("tiki", 3529, "tiki", 3530, false)]
    [DataRow(null, 3529, "tiki", 3529, false)]
    [DataRow("tiki", 0, "tiki", 0, false)]
    public void OwnBestUpload_IsRecognisedByAccountAndTime(
        string? account,
        int localTicks,
        string username,
        int ticks,
        bool expected
    )
        => Assert.AreEqual(expected, TimeTrialIdentity.IsOwnBestUpload(account, localTicks, username, ticks));
}
