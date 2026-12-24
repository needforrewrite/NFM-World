using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Validation;
using NFMWorld.Library.Test.Anticheat;
using NFMWorldLibrary;
using NFMWorldLibrary.Anticheat;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using static NFMWorld.Archive.Test.GameplayKeyFixtures;
using f64Vector3 = FixedMathSharp.Vector3d;

namespace NFMWorld.Archive.Test;

/// <summary>Ranked runs from start to upload, against an Archive that verifies its clients.</summary>
[TestClass]
public class TimeTrialRunTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Rig : IDisposable
    {
        public readonly ManualClock Clock = new();
        public readonly FakeGuard Guard = new();
        public readonly ArchiveAppFactory Factory;
        public HttpClient Client = null!;
        public readonly StageLoader Stage = Stage();
        public readonly Rad3d Car = Car();

        public Rig(bool verifies = true) => Factory = new ArchiveAppFactory
        {
            Clock = Clock, Guard = verifies ? new FakeGuard() : null
        };

        public async Task<Rig> StartAsync(bool addAssets = true)
        {
            Client = await SignInAsync("racer");

            if (addAssets)
            {
                using var scope = Factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
                AddKeyedStock(db, AssetType.Stage, Hash('1'), StageKey(Stage));
                AddKeyedStock(db, AssetType.Car, Hash('2'), CarKey(Car));
                await db.SaveChangesAsync();
            }

            return this;
        }

        public async Task<HttpClient> SignInAsync(string name)
        {
            var client = Factory.CreateClient();
            var register = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(name));
            var token = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            return client;
        }

        public async Task<HttpResponseMessage> SendAsync(
            string path,
            string purpose,
            HttpContent content,
            string[] fields,
            HttpClient? client = null,
            IAnticheat? guard = null
        )
        {
            client ??= Client;
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            var challenge = await (await client.PostAsync("/anticheat/challenge", null)).Content.ReadFromJsonAsync<JsonElement>();
            if (challenge.GetProperty("nonce").GetString() is { } nonce)
                request.Headers.Add(
                    GuardHeader.Name,
                    GuardHeader.Create(guard ?? Guard, purpose, Base64Url.DecodeFromChars(nonce), fields)
                );

            return await client.SendAsync(request);
        }

        public Task<HttpResponseMessage> RunAsync(string? stage = null, string? car = null, IAnticheat? guard = null)
        {
            stage ??= StageKey(Stage);
            car ??= CarKey(Car);

            return SendAsync(
                "/tt/run",
                ProofPurpose.TimeTrialRun,
                JsonContent.Create(new { stageKey = stage, carKey = car }),
                [stage, car],
                guard: guard
            );
        }

        public async Task<(string RunId, int Seed)> RunOkAsync()
        {
            var response = await RunAsync();
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            var run = await response.Content.ReadFromJsonAsync<JsonElement>();

            return (run.GetProperty("runId").GetString()!, run.GetProperty("seed").GetInt32());
        }

        public Task<HttpResponseMessage> FinishAsync(string runId, int ticks, string digest, HttpClient? client = null)
            => SendAsync(
                $"/tt/run/{runId}/finish",
                ProofPurpose.TimeTrialFinish,
                JsonContent.Create(new { ticks, digest }),
                [runId, ticks.ToString(), digest],
                client
            );

        public Task<HttpResponseMessage> UploadAsync(string runId, byte[] file, HttpClient? client = null)
        {
            var form = new MultipartFormDataContent
            { { new ByteArrayContent(file), "file", "run.timetrial" }, { new StringContent(runId), "runId" }
            };

            return SendAsync("/tt/upload", ProofPurpose.TimeTrialUpload, form, [runId, ContentHashes.Of(file)], client);
        }

        public byte[] Seal(byte[] plain) => [.. "NFMWTT2\0"u8, .. Guard.SealReplay(plain)];

        public void Dispose()
        {
            Client?.Dispose();
            Factory.Dispose();
        }
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, await response.Content.ReadAsStringAsync());

        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }

    [TestMethod]
    public async Task Run_EveryAttemptGetsItsOwnIdAndSeed()
    {
        using var rig = await new Rig().StartAsync();
        var first = await rig.RunOkAsync();
        var second = await rig.RunOkAsync();
        Assert.AreNotEqual(first.RunId, second.RunId);
        Assert.AreNotEqual(first.Seed, second.Seed);
    }

    [TestMethod]
    public async Task Run_UnknownStage_IsRefused()
    {
        using var rig = await new Rig().StartAsync();
        Assert.AreEqual("This stage is not an archived stage.", await ErrorOf(await rig.RunAsync(stage: Hash('9'))));
    }

    [TestMethod]
    public async Task Run_WithoutProofFromThisBuild_IsRefused()
    {
        using var rig = await new Rig().StartAsync();
        var bare = await rig.Client.PostAsJsonAsync("/tt/run", new { stageKey = StageKey(rig.Stage), carKey = CarKey(rig.Car) });
        Assert.AreEqual("Ranked times need an official build of NFM World.", await ErrorOf(bare));

        Assert.StartsWith(
            "Anti-cheat check failed: this build",
            await ErrorOf(
                await rig
                    .RunAsync(guard: new FakeGuard(seed: 3))
            )
        );

        rig.Guard.Flags = GuardFlags.Timing;
        Assert.StartsWith("Anti-cheat check failed: the game's clock", await ErrorOf(await rig.RunAsync()));

        rig.Guard.Flags = GuardFlags.SyntheticInput;
        await rig.RunOkAsync();
    }

    [TestMethod]
    public async Task Challenge_WorksOnceAndForAMinute()
    {
        using var rig = await new Rig().StartAsync();
        string stage = StageKey(rig.Stage), car = CarKey(rig.Car);

        async Task<HttpResponseMessage> Send(string header)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/tt/run")
            {
                Content = JsonContent.Create(new { stageKey = stage, carKey = car })
            };
            request.Headers.Add(GuardHeader.Name, header);

            return await rig.Client.SendAsync(request);
        }

        async Task<string> Header()
        {
            var body = await (await rig.Client.PostAsync("/anticheat/challenge", null)).Content.ReadFromJsonAsync<JsonElement>();

            return GuardHeader.Create(
                rig.Guard,
                ProofPurpose.TimeTrialRun,
                Base64Url.DecodeFromChars(body.GetProperty("nonce").GetString()!),
                stage,
                car
            );
        }

        var header = await Header();
        Assert.AreEqual(HttpStatusCode.OK, (await Send(header)).StatusCode);
        Assert.AreEqual("The anti-cheat check expired. Try again.", await ErrorOf(await Send(header)));

        header = await Header();
        rig.Clock.Now += TimeSpan.FromSeconds(61);
        Assert.AreEqual("The anti-cheat check expired. Try again.", await ErrorOf(await Send(header)));
    }

    [TestMethod]
    public async Task Run_MoreThanThirtyAMinute_IsHeldBack()
    {
        using var rig = await new Rig().StartAsync();
        for (var i = 0; i < 30; i++)
            await rig.RunOkAsync();
        Assert.AreEqual(HttpStatusCode.TooManyRequests, (await rig.RunAsync()).StatusCode);
        rig.Clock.Now += TimeSpan.FromSeconds(61);
        await rig.RunOkAsync();
    }

    // 6300 ticks at 63 tps are 100 seconds.
    [TestMethod]
    [DataRow(99.0, false)]
    [DataRow(99.6, true)]
    [DataRow(104.0, true)]
    [DataRow(119.0, true)]
    [DataRow(121.0, false)]
    public async Task Finish_OnlyWhenTheRunTookRealTime(double seconds, bool accepted)
    {
        using var rig = await new Rig().StartAsync();
        var (runId, _) = await rig.RunOkAsync();
        rig.Clock.Now += TimeSpan.FromSeconds(seconds);
        var response = await rig.FinishAsync(runId, 6300, Hash('d'));

        if (accepted)
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        else
            Assert.AreEqual("This run's time did not match real time.", await ErrorOf(response));
    }

    [TestMethod]
    public async Task Finish_SecondReport_OnlyRepeatsTheFirst()
    {
        using var rig = await new Rig().StartAsync();
        var (runId, _) = await rig.RunOkAsync();
        rig.Clock.Now += TimeSpan.FromSeconds(100);
        Assert.AreEqual(HttpStatusCode.OK, (await rig.FinishAsync(runId, 6300, Hash('d'))).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await rig.FinishAsync(runId, 6300, Hash('d'))).StatusCode);
        Assert.Contains("ranked run", await ErrorOf(await rig.FinishAsync(runId, 6300, Hash('e'))));
        using var other = await rig.SignInAsync("other");
        Assert.Contains("ranked run", await ErrorOf(await rig.FinishAsync(runId, 6300, Hash('d'), other)));
    }

    [TestMethod]
    public async Task Upload_PlainOrChangedFile_IsRefusedByAVerifyingArchive()
    {
        using var rig = await new Rig().StartAsync();
        var plain = Replay(rig.Stage, rig.Car);
        Assert.AreEqual("The replay could not be verified.", await ErrorOf(await rig.UploadAsync("x", plain)));
        var file = rig.Seal(plain);
        file[^1] ^= 1;
        Assert.AreEqual("The replay could not be verified.", await ErrorOf(await rig.UploadAsync("x", file)));
    }

    /// <summary>The whole way: run, drive, finish, upload, through the real validator.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Upload_FinishedRun_IsRankedOnceAndStoredInTheClear(bool verifies)
    {
        if (ArchiveAppFactory.ValidatorPath is null)
            Assert.Inconclusive("The validator executable was not built beside the tests.");

        using var rig = await new Rig(verifies).StartAsync(addAssets: false);
        var (stage, car, stageFile, carFile) = await AddDrivableAsync(rig);
        string stageKey = StageKey(stage), carKey = CarKey(car);
        var started = await rig.RunAsync(stageKey, carKey);
        Assert.AreEqual(HttpStatusCode.OK, started.StatusCode, await started.Content.ReadAsStringAsync());
        var run = await started.Content.ReadFromJsonAsync<JsonElement>();
        var runId = run.GetProperty("runId").GetString()!;
        var seed = run.GetProperty("seed").GetInt32();

        var ticks = await DriveAsync(rig, stage, car, seed, stageFile, carFile);
        var plain = Recording(stage, car, ticks, runId, seed).ToBytes();
        var file = verifies ? rig.Seal(plain) : plain;

        Assert.Contains("ranked run", await ErrorOf(await rig.UploadAsync(runId, file)), "not finished yet");

        rig.Clock.Now += TimeSpan.FromSeconds(ticks / 63.0 + 4);
        Assert.AreEqual(HttpStatusCode.OK, (await rig.FinishAsync(runId, ticks, ContentHashes.Of(plain))).StatusCode);

        // Another seed or another recording is not the run that was finished.
        var forged = Recording(stage, car, ticks, runId, seed + 1).ToBytes();
        Assert.Contains("ranked run", await ErrorOf(await rig.UploadAsync(runId, verifies ? rig.Seal(forged) : forged)));
        using (var other = await rig.SignInAsync("other"))
            Assert.Contains("ranked run", await ErrorOf(await rig.UploadAsync(runId, file, other)));

        // A slow or offline connection has a week.
        rig.Clock.Now += TimeSpan.FromDays(6);
        var uploaded = await rig.UploadAsync(runId, file);
        Assert.AreEqual(HttpStatusCode.OK, uploaded.StatusCode, await uploaded.Content.ReadAsStringAsync());
        var result = await uploaded.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("recorded", result.GetProperty("status").GetString());

        var repeated = await (await rig.UploadAsync(runId, file)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("already recorded", repeated.GetProperty("status").GetString());
        Assert.AreEqual(ticks, repeated.GetProperty("totalTicks").GetInt32());

        var board = await rig.Client.GetFromJsonAsync<JsonElement>($"/tt/leaderboard?stageKey={stageKey}&carKey={carKey}");
        Assert.AreEqual(1, board.GetArrayLength());
        Assert.AreEqual(ticks, board[0].GetProperty("totalTicks").GetInt32());
        Assert.AreEqual(verifies, board[0].GetProperty("isVerified").GetBoolean());

        var stored = await rig.Client.GetByteArrayAsync(board[0].GetProperty("replayUrl").GetString());
        CollectionAssert.AreEqual(plain, stored);
    }

    [TestMethod]
    public async Task Leaderboard_TimesFromBeforeAnticheat_StayRankedAndAreMarked()
    {
        using var rig = await new Rig().StartAsync();

        using (var scope = rig.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArchiveDbContext>();
            db.TimeTrials.Add(new TimeTrial
            {
                User = db.Users.Single(), StageHash = Hash('1'), CarHash = Hash('2'), StageKey = StageKey(rig.Stage),
                CarKey = CarKey(rig.Car), StageName = "s", CarName = "c", StoragePath = "test/old", TotalTicks = 2000,
                ReplayVersion = 17
            });
            await db.SaveChangesAsync();
        }

        var board = await rig.Client.GetFromJsonAsync<JsonElement>(
            $"/tt/leaderboard?stageKey={StageKey(rig.Stage)}&carKey={CarKey(rig.Car)}"
        );
        Assert.AreEqual(1, board.GetArrayLength());
        Assert.Contains("Before anticheat", await rig.Client.GetStringAsync("/leaderboards"));
    }

    private static SavedTimeTrial Recording(StageLoader stage, Rad3d car, int ticks, string runId, int seed)
    {
        var replay = new SavedTimeTrial("custom/car", "custom/stage", stage, car) { RunId = runId, RunSeed = seed };
        var frame = default(CarFrame);
        frame.TheBitFlags.Up = true;
        for (var i = 0; i < ticks; i++)
            replay.DemoData.Ticks.Add(frame);

        return replay;
    }

    /// <summary>Two gates straight ahead of the start, and a shipped car.</summary>
    private static async Task<(StageLoader Stage, Rad3d Car, string StageFile, string CarFile)> AddDrivableAsync(Rig rig)
    {
        var shipped = Path.GetDirectoryName(ArchiveAppFactory.ValidatorPath)!;
        var package = StockCatalog.Find(shipped, AssetKind.Car, "nfmm/2000tornados")!;
        var car = ((RadpackRad3d)RadpackSerializer.Deserialize(package.Bytes)).Rad;
        var stage = Stage("Straight");
        stage.nlaps = 1;
        (stage.maxr, stage.maxl, stage.maxt, stage.maxb) = (40_000, -40_000, 40_000, -40_000);
        foreach (var z in new[] { 6_000, 14_000 })
            stage.pieces.Add(
                new PiecePlacement(
                    PiecePlacementType.CheckPoint,
                    new Rad3d([], castsShadow: false, fileName: "gate"),
                    new f64Vector3(0, World.Ground, z),
                    f64Euler.Identity
                )
            );

        var stageBytes = StageBytes(stage);
        using var scope = rig.Factory.Services.CreateScope();
        var stageRow = await AddUploadAsync(scope.ServiceProvider, AssetType.Stage, "Straight", stageBytes);
        var carRow = await AddUploadAsync(scope.ServiceProvider, AssetType.Car, "Tornado", package.Bytes);
        var root = scope.ServiceProvider.GetRequiredService<FileStorage>().Root;

        return (stage, car, Path.Combine(root, stageRow.StoragePath), Path.Combine(root, carRow.StoragePath));
    }

    /// <summary>How many ticks full throttle takes on this seed, according to the validator.</summary>
    private static async Task<int> DriveAsync(Rig rig, StageLoader stage, Rad3d car, int seed, string stageFile, string carFile)
    {
        var path = Path.GetTempFileName();

        try
        {
            await File.WriteAllBytesAsync(path, Recording(stage, car, 3000, "probe", seed).ToBytes());
            var result = await rig.Factory.Services.GetRequiredService<ValidatorRunner>()
                .RunAsync("tt-sim", [path, "Straight", "Tornado", stageFile, carFile], CancellationToken.None);
            Assert.IsNotNull(result.Output, result.Error);

            return result.Output.Value.TryGetProperty("elapsedTicks", out var elapsed)
                ? elapsed.GetInt32()
                : throw new AssertFailedException(result.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
