using Microsoft.VisualStudio.TestTools.UnitTesting;
using NFMWorld.Gameplay;

namespace NFMWorld.Library.Test;

[TestClass]
public class ArchivePreviewRequestTests
{
    [TestMethod]
    public void Parse_TimeTrialMode_CarriesTheReplayId()
    {
        var request = ArchivePreviewRequest.Parse("timetrial", null, "https://assets.example", "42");

        Assert.IsNotNull(request);
        Assert.AreEqual(ArchivePreviewMode.TimeTrial, request.Mode);
        Assert.AreEqual(42, request.ReplayId);
        Assert.AreEqual("", request.Hash);
        Assert.AreEqual("https://assets.example", request.ArchiveUrl);
    }

    [TestMethod]
    public void Parse_ReplayAlias_IsTimeTrialToo()
    {
        var request = ArchivePreviewRequest.Parse("REPLAY", "", null, "7");

        Assert.IsNotNull(request);
        Assert.AreEqual(ArchivePreviewMode.TimeTrial, request.Mode);
        Assert.AreEqual(7, request.ReplayId);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("0")]
    [DataRow("-3")]
    [DataRow("abc")]
    public void Parse_TimeTrialModeWithBadReplayId_ReportsZeroForThePhaseToReject(string? replayId)
    {
        var request = ArchivePreviewRequest.Parse("timetrial", null, null, replayId);

        Assert.IsNotNull(request);
        Assert.AreEqual(0, request.ReplayId);
    }

    [TestMethod]
    public void Parse_ModelMode_StillRequiresAHash()
    {
        Assert.IsNull(ArchivePreviewRequest.Parse("model", null, null, "42"));
        Assert.IsNull(ArchivePreviewRequest.Parse("model", " ", null));

        var request = ArchivePreviewRequest.Parse("model", "abc", null, "42");

        Assert.IsNotNull(request);
        Assert.AreEqual(ArchivePreviewMode.Model, request.Mode);
        Assert.AreEqual(0, request.ReplayId);
    }
}
