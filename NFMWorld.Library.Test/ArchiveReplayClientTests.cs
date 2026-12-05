using System.Net;
using System.Text;
using NFMWorldLibrary.Content;

namespace NFMWorld.Library.Test;

[TestClass]
public class ArchiveReplayClientTests
{
    private static readonly string StageKey = new('a', 64);
    private static readonly string CarKey = new('b', 64);

    private sealed class StubHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requested = request.RequestUri;

            return Task.FromResult(
                new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
            );
        }
    }

    private static ArchiveReplayClient Client(StubHandler handler)
        => new("https://archive.test", new HttpClient(handler));

    [TestMethod]
    public async Task Leaderboard_QueriesByGameplayKeys()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            """[{"id":3,"username":"tiki","totalTicks":3529,"replayVersion":7}]"""
        );
        using var client = Client(handler);

        var rows = await client.LeaderboardAsync(StageKey, CarKey, 10, CancellationToken.None);

        Assert.AreEqual($"?stageKey={StageKey}&carKey={CarKey}&limit=10", handler.Requested!.Query);
        Assert.AreEqual("/tt/leaderboard", handler.Requested.AbsolutePath);
        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual("tiki", rows[0].Username);
        Assert.AreEqual(3529, rows[0].TotalTicks);
    }

    [TestMethod]
    public async Task Leaderboard_SurfacesTheArchivesOutOfDateMessage()
    {
        const string message = "This game version is out of date. Update the game to use time trial leaderboards.";
        using var client = Client(new StubHandler(HttpStatusCode.BadRequest, $$"""{"error":"{{message}}"}"""));

        var ex = await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => client.LeaderboardAsync(StageKey, CarKey, 10, CancellationToken.None)
        );

        Assert.AreEqual(message, ex.Message);
        Assert.AreEqual(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [TestMethod]
    public async Task Leaderboard_WithoutAnErrorBodyKeepsTheStatusFailure()
    {
        using var client = Client(new StubHandler(HttpStatusCode.InternalServerError, "oops"));

        var ex = await Assert.ThrowsExactlyAsync<HttpRequestException>(
            () => client.LeaderboardAsync(StageKey, CarKey, 10, CancellationToken.None)
        );

        Assert.AreEqual(HttpStatusCode.InternalServerError, ex.StatusCode);
    }

    [TestMethod]
    public async Task Browse_ParsesGameplayKeys()
    {
        var handler = new StubHandler(
            HttpStatusCode.OK,
            $$"""
              {"items":[{"id":9,"username":"tiki","stageName":"nfm2/1_introductory","carName":"nfmm/radicalone",
              "stageKey":"{{StageKey}}","carKey":"{{CarKey}}","totalTicks":3529,"replayVersion":7}],"nextCursor":null}
              """
        );
        using var client = Client(handler);

        var page = await client.BrowseAsync(null, 10, null, CancellationToken.None);

        var replay = page.Items.Single();
        Assert.AreEqual(StageKey, replay.StageKey);
        Assert.AreEqual(CarKey, replay.CarKey);
        Assert.IsNull(page.NextCursor);
    }
}
