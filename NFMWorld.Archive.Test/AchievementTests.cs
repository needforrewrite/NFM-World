using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Archive.Test;

[TestClass]
public class AchievementTests
{
    private static MatchResultRequest Match(
        string stage,
        ResultPlayer player,
        int seconds = 500,
        string mode = "nfmm/pvp",
        string constraint = "racing",
        bool stockLaps = true,
        string opponentCar = "nfmm/king"
    ) => new(
        "k",
        mode,
        stage,
        null,
        TimeSpan.FromSeconds(seconds).Ticks,
        [player, new ResultPlayer(2, 1, null, false, opponentCar)],
        Constraint: constraint,
        StockLaps: stockLaps
    );

    private static ResultPlayer Player(
        string car,
        int kills = 0,
        string[]? killed = null,
        string[]? hitBy = null,
        params string[] feats
    )
        => new(1, 0, null, false, car, kills, KilledCars: killed, HitByCars: hitBy, Feats: feats.ToDictionary(f => f, _ => 1));

    private static string[] Raced(MatchResultRequest match) => [.. RaceGoals.Earned(match, match.Players[0], true, false)];

    [TestMethod]
    [DataRow("nfm1/11_madparty", "nfmm/nimi", "rough_party")]
    [DataRow("nfm2/17_madparty", "nfmm/king", "")]
    [DataRow("nfm2/7_garden", "nfmm/king", "nine_laps")]
    [DataRow("nfm2/6_stretch", "nfmm/nimi", "stretch_nimi")]
    [DataRow("nfm2/9_majestic", "nfmm/king", "king")]
    [DataRow("nfm2/13_diggers", "nfmm/masheen", "digger")]
    [DataRow("nfm1/10_confusion", "nfmm/formula7", "")]
    public void StageGoals_NeedTheRightCar(string stage, string car, string goal)
        => CollectionAssert.AreEqual(goal.Length == 0 ? [] : new[] { goal }, Raced(Match(stage, Player(car))));

    [TestMethod]
    public void UndamagedGoals_NeedTheFeat()
    {
        CollectionAssert.Contains(Raced(Match("nfm1/10_confusion", Player("nfmm/formula7", feats: "Undamaged"))), "nifty_7");
        CollectionAssert.Contains(Raced(Match("nfm2/16_4dv", Player("nfmm/lescrab", feats: "Undamaged"))), "4d_nightmare");
        CollectionAssert.DoesNotContain(Raced(Match("nfm2/16_4dv", Player("nfmm/king", feats: "Undamaged"))), "4d_nightmare");
    }

    [TestMethod]
    [DataRow("nfmm/policecops", null, true)]
    [DataRow("nfmm/policecops", "nfmm/policecops", false)]
    [DataRow("nfmm/king", null, false)]
    public void Twelve_NeedsASwordInTheRaceThatNeverHits(string opponent, string? hitBy, bool earned)
        => Assert.AreEqual(
            earned,
            Raced(
                Match("nfm2/4_twisted", Player("nfmm/nimi", hitBy: hitBy is null ? null : [hitBy]), opponentCar: opponent)
            ).Contains("twelve")
        );

    [TestMethod]
    [DataRow(59, "nfmm/king", true, true)]
    [DataRow(60, "nfmm/king", true, false)]
    [DataRow(0, "nfmm/king", true, false)]
    [DataRow(59, "archive/abc", true, false)]
    [DataRow(59, "nfmm/king", false, false)]
    public void TimeGoals_NeedABaseCarAndFullLaps(int seconds, string car, bool stockLaps, bool earned)
        => Assert.AreEqual(
            earned,
            Raced(Match("nfm2/6_stretch", Player(car), seconds, stockLaps: stockLaps)).Contains("time_stretch")
        );

    [TestMethod]
    public void AnyModeGoals_DoNotNeedAWin()
    {
        string[] Lost(MatchResultRequest match) => [.. RaceGoals.Earned(match, match.Players[0], false, false)];

        CollectionAssert.AreEquivalent(
            new[] { "multikill_4", "c_beast" },
            Lost(Match("s", Player("nfmm/nimi", 4, ["nfmm/KING"])))
        );
        Assert.IsEmpty(Lost(Match("s", Player("nfmm/king", 1, ["nfmm/king"], feats: "Overkill"))));
        CollectionAssert.Contains(Lost(Match("s", Player("x", feats: "Overkill"), mode: "nfmm/deathmatch")), "overkill");
        CollectionAssert.Contains(Lost(Match("s", Player("x", feats: "Revived"), constraint: "both")), "revived");
        Assert.IsEmpty(Lost(Match("s", Player("x", feats: "Revived"), constraint: "racing")));
        Assert.IsEmpty(Lost(Match("nfm2/6_stretch", Player("nfmm/nimi"), 30)));
    }

    [TestMethod]
    public async Task Catalog_AchievementsAreNamed_AndTheirStatsAreKnown()
    {
        using var factory = new ArchiveAppFactory();
        using var scope = factory.Services.CreateScope();
        var items = await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>().CosmeticItems
            .Where(i => i.Source == CosmeticSource.Achievement).ToListAsync();
        var known = AchievementStats.Goals.Concat(AchievementStats.Totals).Select(stat => stat.Key).ToHashSet();

        Assert.HasCount(46, items);
        Assert.HasCount(46, items.Select(i => i.AchievementName).Distinct().ToArray());
        foreach (var item in items)
            Assert.Contains(item.AchievementStat!, known, item.AchievementName);
        // A goal without an achievement would never be shown.
        foreach (var goal in AchievementStats.Goals)
            Assert.IsTrue(items.Any(i => i.AchievementStat == goal.Key), goal.Key);
    }

    [TestMethod]
    public async Task ReportedFeats_GrantAchievements_AndUnknownOnesAreIgnored()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var (alice, client) = await RegisterAsync(factory, "alice");
        var (bob, _) = await RegisterAsync(factory, "bobby");
        var json = JsonSerializer.Serialize(new
        {
            matchKey = "m", gamemode = "nfmm/pvp", stageName = "nfm2/6_stretch", constraint = "racing",
            durationTicks = TimeSpan.FromSeconds(55).Ticks,
            players = new object[]
            {
                new
                {
                    accountId = alice, finishPosition = 0, isBot = false, carName = "nfmm/nimi",
                    feats = new Dictionary<string, int> { ["SuperStar"] = 2, ["Cheating"] = 9, ["3"] = 9 }
                },
                new { accountId = bob, finishPosition = 1, isBot = false }
            }
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/results/match");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(
            NFMWorldLibrary.Multiplayer.HmacAuth.SignWithNonce(
                "POST",
                "/results/match",
                Encoding.UTF8.GetBytes(json),
                TrustedArchiveAppFactory.KeyId,
                TrustedArchiveAppFactory.Secret,
                "n"
            )
        );
        using var server = factory.CreateClient();
        Assert.AreEqual(HttpStatusCode.OK, (await server.SendAsync(request)).StatusCode);

        CollectionAssert.AreEquivalent(
            new[] { "Super Stars", "Superstar Trail", "Stretched Stripes", "Sunset Stretch", "First Win Dots" },
            await ItemsAsync(client)
        );
        using var scope = factory.Services.CreateScope();
        Assert.IsFalse(
            await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>().UserStats
                .AnyAsync(s => s.Key.StartsWith("feat:") && s.Key != "feat:SuperStar")
        );
    }

    [TestMethod]
    public async Task CampaignRun_GrantsWhatItWasDrivenFor()
    {
        using var factory = new ArchiveAppFactory();
        var (_, client) = await RegisterAsync(factory, "alice");
        var response = await client.PostAsJsonAsync(
            "/campaign/complete",
            new { campaign = "nfm1", runId = Guid.NewGuid(), startersOnly = true, onlyCar = "nfmm/nimi" }
        );
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var items = await ItemsAsync(client);
        // The campaign also drops one random NFM 1 skin.
        Assert.HasCount(4, items);
        CollectionAssert.IsSubsetOf(new[] { "Madness Checker", "Starter Stripes", "Mini Dots" }, items);
    }

    [TestMethod]
    public async Task Migration_MovesTheOldAchievements_ButNotEditedOnes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nfmw-ach-{Guid.NewGuid():N}.db");

        try
        {
            await using var db = new ArchiveDbContext(
                new DbContextOptionsBuilder<ArchiveDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options
            );
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261224120000_InventorySeen");

            foreach (var (key, stat, threshold) in new[]
            {
                ("toxic-fire", "kills", 250), ("explosion", "wasting_wins", 10), ("skid-red", "race_wins", 7)
            })
                await db.Database.ExecuteSqlAsync(
                    $"""
                     INSERT INTO "CosmeticItems" ("SeedKey", "Name", "Kind", "Value", "Colors", "Dyeable", "Rarity", "Source",
                         "AchievementStat", "AchievementThreshold", "Enabled")
                     VALUES ({"achievement:" + key}, {key}, 'SkidMarks', '', '', 0, 'Rare', 'Achievement', {stat}, {threshold}, 1)
                     """
                );
            await migrator.MigrateAsync();
            await CosmeticCatalog.SeedAsync(db, CancellationToken.None);

            var items = await db.CosmeticItems.AsNoTracking().Where(i => i.Source == CosmeticSource.Achievement)
                .ToDictionaryAsync(i => i.SeedKey!["achievement:".Length..]);
            Assert.HasCount(46, items);
            Assert.AreEqual(("kills", 500L, "Demolisher"), Rule(items["toxic-fire"]));
            Assert.AreEqual(("won_wasting", 100L, "Casco Won't Cover This"), Rule(items["explosion"]));
            Assert.AreEqual(("race_wins", 7L, null), Rule(items["skid-red"]));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }

        static (string?, long, string?) Rule(CosmeticDefinition item)
            => (item.AchievementStat, item.AchievementThreshold, item.AchievementName);
    }

    private static async Task<string[]> ItemsAsync(HttpClient client)
        => [.. (await client.GetFromJsonAsync("/inventory", InventoryJsonContext.Default.InventoryResponse))!.Items.Select(i => i.Name)];

    private static async Task<(int Id, HttpClient Client)> RegisterAsync(ArchiveAppFactory factory, string name)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(name));
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var scope = factory.Services.CreateScope();

        return (
            await scope.ServiceProvider.GetRequiredService<ArchiveDbContext>().Users
                .Where(u => u.UsernameNormalized == name).Select(u => u.Id).SingleAsync(),
            client
        );
    }
}
