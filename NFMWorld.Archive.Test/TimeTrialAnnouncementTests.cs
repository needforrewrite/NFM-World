using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace NFMWorld.Archive.Test;

/// <summary>
/// The time-trial Discord announcement: one post per recorded time, never on a refused upload,
/// and a Discord outage never fails the upload that triggered it.
/// </summary>
[TestClass]
public class TimeTrialAnnouncementTests
{
    private static readonly string StageKey = new('a', 64);
    private static readonly string CarKey = new('b', 64);

    // 3780 ticks at 63 tps is exactly one minute.
    private static TimeTrialAnnouncement Announcement(
        int ticks = 3780,
        int? previous = null,
        bool record = true,
        int position = 1,
        int total = 1,
        string? displaced = null
    )
        => new("racer", "Coast", "Radical One", StageKey, CarKey, ticks, previous, record, position, total, displaced);

    [TestMethod]
    public async Task AnnounceAsync_RecordedTrial_PostsEmbedLinkingTheBoard()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await Service(handler).AnnounceAsync(Announcement(), CancellationToken.None);

        Assert.HasCount(1, handler.Bodies);
        Assert.AreEqual("https://discord.test/webhook", handler.Requests.Single().ToString());

        using var payload = JsonDocument.Parse(handler.Bodies[0]);
        Assert.AreEqual(0, payload.RootElement.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());

        var embed = payload.RootElement.GetProperty("embeds")[0];
        Assert.AreEqual("New board record on Coast", embed.GetProperty("title").GetString());
        Assert.AreEqual(
            $"https://archive.test/leaderboards?stageKey={StageKey}&carKey={CarKey}",
            embed.GetProperty("url").GetString()
        );

        var fields = embed.GetProperty("fields");
        Assert.AreEqual("racer", fields[0].GetProperty("value").GetString());
        Assert.AreEqual("Radical One", fields[1].GetProperty("value").GetString());
        Assert.AreEqual("1:00.000", fields[2].GetProperty("value").GetString());
        Assert.AreEqual("Position", fields[3].GetProperty("name").GetString());
        Assert.AreEqual("#1 of 1", fields[3].GetProperty("value").GetString());
        Assert.AreEqual(4, fields.GetArrayLength());
    }

    [TestMethod]
    public async Task AnnounceAsync_Improvement_AddsTheImprovedByField()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        // 3843 ticks is 61 seconds, so the run improved on the previous time by one second.
        await Service(handler).AnnounceAsync(Announcement(previous: 3843, record: false), CancellationToken.None);

        using var payload = JsonDocument.Parse(handler.Bodies.Single());
        var embed = payload.RootElement.GetProperty("embeds")[0];
        Assert.AreEqual("New time trial on Coast", embed.GetProperty("title").GetString());

        var fields = embed.GetProperty("fields");
        Assert.AreEqual("Position", fields[3].GetProperty("name").GetString());
        Assert.AreEqual("Improved by", fields[4].GetProperty("name").GetString());
        Assert.AreEqual("0:01.000", fields[4].GetProperty("value").GetString());
    }

    [TestMethod]
    public async Task AnnounceAsync_NotLast_NamesTheDisplacedDriver()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await Service(handler)
            .AnnounceAsync(
                Announcement(previous: 3843, record: false, position: 3, total: 10, displaced: "rival"),
                CancellationToken.None
            );

        using var payload = JsonDocument.Parse(handler.Bodies.Single());
        var fields = payload.RootElement.GetProperty("embeds")[0].GetProperty("fields");
        Assert.AreEqual("Position", fields[3].GetProperty("name").GetString());
        Assert.AreEqual("#3 of 10", fields[3].GetProperty("value").GetString());
        Assert.AreEqual("Displaced", fields[4].GetProperty("name").GetString());
        Assert.AreEqual("rival", fields[4].GetProperty("value").GetString());
        Assert.AreEqual("Improved by", fields[5].GetProperty("name").GetString());
    }

    [TestMethod]
    public async Task AnnounceAsync_Last_HasNoDisplacedField()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);

        await Service(handler).AnnounceAsync(Announcement(position: 4, total: 4), CancellationToken.None);

        using var payload = JsonDocument.Parse(handler.Bodies.Single());
        var fields = payload.RootElement.GetProperty("embeds")[0].GetProperty("fields");
        Assert.AreEqual("#4 of 4", fields[3].GetProperty("value").GetString());
        Assert.AreEqual(4, fields.GetArrayLength());
    }

    [TestMethod]
    public async Task AnnounceAsync_NoWebhookConfigured_PostsNothing()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);
        var options = new ArchiveOptions { DiscordTimeTrialWebhookUrl = "", PublicSiteUrl = "https://archive.test" };

        await Service(handler, options).AnnounceAsync(Announcement(), CancellationToken.None);

        Assert.IsEmpty(handler.Bodies);
    }

    [TestMethod]
    public async Task AnnounceAsync_DiscordRefuses_DoesNotThrow()
    {
        var handler = new RecordingHandler(HttpStatusCode.InternalServerError);

        await Service(handler).AnnounceAsync(Announcement(), CancellationToken.None);

        Assert.HasCount(1, handler.Bodies);
    }

    [TestMethod]
    public async Task Upload_Refused_PostsNoAnnouncement()
    {
        var handler = new RecordingHandler(HttpStatusCode.NoContent);
        using var factory = new ArchiveAppFactory
        {
            DiscordTimeTrialWebhookUrl = "https://discord.test/webhook",
            DiscordWebhookHandler = handler
        };
        using var client = factory.CreateClient();
        var registered = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration("racer"));
        var token = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[64]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "replay.timetrial");

        using var response = await client.PostAsync("/tt/upload", form);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsEmpty(handler.Bodies);
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static TimeTrialAnnouncements Service(HttpMessageHandler handler, ArchiveOptions? options = null)
        => new(
            options
            ?? new ArchiveOptions
            {
                DiscordTimeTrialWebhookUrl = "https://discord.test/webhook",
                PublicSiteUrl = "https://archive.test"
            },
            new SingleClientFactory(handler),
            NullLogger<TimeTrialAnnouncements>.Instance
        );

    private sealed class RecordingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<Uri> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(request.RequestUri!);
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));

            return new HttpResponseMessage(status);
        }
    }
}
