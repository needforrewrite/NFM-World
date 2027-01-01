using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Inventory;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;

namespace NFMWorld.Archive.Test;

/// <summary>Trusted server key, guaranteed drops and no cooldown unless a test says otherwise.</summary>
public sealed class CosmeticArchiveAppFactory : ArchiveAppFactory
{
    public const string KofiToken = "kofi-test-token";
    public TimeSpan Cooldown { get; init; }
    public int DailyLimit { get; init; } = 100;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(
            "Archive:TrustedServerKeys",
            $"{TrustedArchiveAppFactory.KeyId}={Convert.ToBase64String(TrustedArchiveAppFactory.Secret)}"
        );
        builder.UseSetting("Archive:KofiVerificationToken", KofiToken);
        builder.UseSetting("Archive:DropChance", "1");
        builder.UseSetting("Archive:DropCooldown", Cooldown.ToString());
        builder.UseSetting("Archive:DropDailyLimit", DailyLimit.ToString());
    }
}

[TestClass]
public class CosmeticInventoryTests
{
    private sealed record Player(int Id, HttpClient Client);

    private static async Task<Player> RegisterAsync(ArchiveAppFactory factory, string name)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/auth/register", ArchiveAppFactory.Registration(name));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new Player(
            await WithDb(factory, db => db.Users.Where(u => u.UsernameNormalized == name).Select(u => u.Id).SingleAsync()),
            client
        );
    }

    private static async Task<T> WithDb<T>(ArchiveAppFactory factory, Func<ArchiveDbContext, Task<T>> read)
    {
        using var scope = factory.Services.CreateScope();

        return await read(scope.ServiceProvider.GetRequiredService<ArchiveDbContext>());
    }

    private static async Task ReportAsync(
        ArchiveAppFactory factory,
        string matchKey,
        int winner,
        int loser,
        bool eligible = true,
        int winnerKills = 0
    )
    {
        var json = JsonSerializer.Serialize(
            new
            {
                matchKey,
                gamemode = "nfmm/pvp",
                stageName = "s",
                durationTicks = 1,
                dropEligible = eligible,
                constraint = "wasting",
                players = new object[]
                {
                    new { accountId = winner, finishPosition = 0, isBot = false, kills = winnerKills, carName = "c" },
                    new { accountId = loser, finishPosition = 1, isBot = false, deaths = 1 }
                }
            }
        );
        using var request = new HttpRequestMessage(HttpMethod.Post, "/results/match");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(
            HmacAuth.SignWithNonce(
                "POST",
                "/results/match",
                Encoding.UTF8.GetBytes(json),
                TrustedArchiveAppFactory.KeyId,
                TrustedArchiveAppFactory.Secret,
                Guid.NewGuid().ToString("N")
            )
        );
        using var client = factory.CreateClient();
        Assert.AreEqual(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
    }

    private static async Task<InventoryResponse> InventoryAsync(Player player)
        => (await player.Client.GetFromJsonAsync("/inventory", InventoryJsonContext.Default.InventoryResponse))!;

    [TestMethod]
    public async Task Catalog_ListsEverythingObtainable_ForStaffOnly()
    {
        using var factory = new ArchiveAppFactory();
        using var anonymous = factory.CreateClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/inventory/catalog")).StatusCode);

        var alice = await RegisterAsync(factory, "alice");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await alice.Client.GetAsync("/inventory/catalog")).StatusCode);

        var total = await WithDb(
            factory,
            async db =>
            {
                await db.Users.Where(u => u.Id == alice.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Moderator));
                await db.CosmeticItems.Where(i => i.SeedKey == "coat:flake")
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Enabled, false));
                await db.CosmeticItems.Where(i => i.SeedKey == "coat:speed")
                .ExecuteUpdateAsync(s => s.SetProperty(
                        i => i.EventStartsAtUnixMs,
                        DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds()
                    )
                    );

                return await db.CosmeticItems.CountAsync();
            }
        );

        var items = (await alice.Client.GetFromJsonAsync(
            "/inventory/catalog",
            InventoryJsonContext.Default.EntitlementsResponse
        ))!.Items;
        Assert.HasCount(total - 2, items);
        Assert.IsFalse(items.Any(i => i.Kind == CosmeticKind.Coat));
        Assert.IsTrue(items.Any(i => i is { Kind: CosmeticKind.Skin, Value: "nfmm/king|NFM 1" }));
        Assert.IsEmpty((await InventoryAsync(alice)).Items);
    }

    /// <summary>Leaves one item to be had from a race and returns its id.</summary>
    private static Task<int> OnlyDropAsync(ArchiveAppFactory factory) => WithDb(
        factory,
        async db =>
        {
            var id = await db.CosmeticItems.Where(i => i.SeedKey == "coat:flake").Select(i => i.Id).SingleAsync();
            await db.CosmeticItems.Where(
                i => (i.Source == CosmeticSource.Drop || i.Source == CosmeticSource.Achievement) && i.Id != id
            )
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Enabled, false));

            return id;
        }
    );

    [TestMethod]
    public async Task Drops_NeedAnEligibleMatch_GoToTheWinner_AndDuplicatesBecomePoints()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var bob = await RegisterAsync(factory, "bobby");
        var flake = await OnlyDropAsync(factory);

        await ReportAsync(factory, "untrusted", alice.Id, bob.Id, eligible: false);
        Assert.IsEmpty((await InventoryAsync(alice)).Items);

        await ReportAsync(factory, "first", alice.Id, bob.Id);
        await ReportAsync(factory, "first", alice.Id, bob.Id);
        var after = await InventoryAsync(alice);
        Assert.AreEqual(flake, after.Items.Single().Id);
        Assert.AreEqual(0, after.MadnessPoints);
        Assert.IsNull(after.LastDuplicate);
        Assert.IsEmpty((await InventoryAsync(bob)).Items);

        await ReportAsync(factory, "second", alice.Id, bob.Id);
        // Flake is rare.
        after = await InventoryAsync(alice);
        Assert.AreEqual(60, after.MadnessPoints);
        Assert.AreEqual(flake, after.LastDuplicate!.Item.Id);
        Assert.AreEqual(60, after.LastDuplicate.Points);
        Assert.IsNull((await InventoryAsync(bob)).LastDuplicate);
    }

    [TestMethod]
    [DataRow(30, 100, 1)]
    [DataRow(0, 2, 2)]
    public async Task Drops_AreRateLimited(int cooldownMinutes, int dailyLimit, int expected)
    {
        using var factory = new CosmeticArchiveAppFactory
        {
            Cooldown = TimeSpan.FromMinutes(cooldownMinutes),
            DailyLimit = dailyLimit
        };
        var alice = await RegisterAsync(factory, "alice");
        var bob = await RegisterAsync(factory, "bobby");

        for (var i = 0; i < 3; i++)
            await ReportAsync(factory, "m" + i, alice.Id, bob.Id);

        Assert.AreEqual(expected, await WithDb(factory, db => db.DropLog.CountAsync(d => d.UserId == alice.Id)));
    }

    [TestMethod]
    public async Task DevTrail_IsGrantedOnceToEveryoneInAnEligibleMatchWithAnAdmin()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var admin = await RegisterAsync(factory, "admin1");
        var other = await RegisterAsync(factory, "other");
        await WithDb(
            factory,
            db => db.Users.Where(u => u.Id == admin.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Admin))
        );

        await ReportAsync(factory, "untrusted", admin.Id, other.Id, eligible: false);
        Assert.IsEmpty((await InventoryAsync(other)).Items);

        await ReportAsync(factory, "one", admin.Id, other.Id);
        await ReportAsync(factory, "two", admin.Id, other.Id);

        // The loser gets no drops, so the dev trail is all they have.
        Assert.AreEqual("Played with a Dev", (await InventoryAsync(other)).Items.Single().Name);
    }

    [TestMethod]
    public async Task InventoryChanges_SignalsGrantsAndPreservesLaterItems()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var before = await InventoryAsync(alice);
        var pending = before.Owned!.Count(item => item.New);
        var change = alice.Client.GetAsync($"/inventory/changes?pending={pending}");
        var ids = await WithDb(
            factory,
            db => db.CosmeticItems.OrderBy(item => item.Id)
                .Select(item => item.Id).Take(3).ToArrayAsync()
        );
        Task<bool> Grant(int id) => WithDb(factory, db =>
            CosmeticInventory.GrantAsync(db, alice.Id, id, CosmeticSource.AdminGrant, default));

        Assert.IsTrue(await Grant(ids[0]));
        using var signal = await change.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(HttpStatusCode.OK, signal.StatusCode);
        Assert.IsTrue(await Grant(ids[1]));
        var batch = (await InventoryAsync(alice)).Owned!.Where(item => item.New).Select(item => item.Id).ToArray();
        Assert.AreEqual(pending + 2, batch.Length);

        Assert.IsTrue(await Grant(ids[2]));
        using var seen = await alice.Client.PostAsJsonAsync("/inventory/seen", new SeenItemsRequest(batch));
        Assert.AreEqual(HttpStatusCode.NoContent, seen.StatusCode);
        var remaining = (await InventoryAsync(alice)).Owned!.Single(item => item.New);
        Assert.AreEqual(ids[2], remaining.Id);
        Assert.AreEqual("Gift from the staff", remaining.From);
    }

    [TestMethod]
    public async Task Achievement_IsGrantedWhenTheStatReachesItsThreshold()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var bob = await RegisterAsync(factory, "bobby");

        await ReportAsync(factory, "a", alice.Id, bob.Id, eligible: false, winnerKills: 49);
        Assert.DoesNotContain("Cold Fire", (await InventoryAsync(alice)).Items.Select(i => i.Name));

        await ReportAsync(factory, "b", alice.Id, bob.Id, eligible: false, winnerKills: 1);
        var inventory = await InventoryAsync(alice);
        var item = inventory.Items.Single(i => i.Name == "Cold Fire");
        Assert.AreEqual(
            new OwnedItemInfo(
                item.Id,
                "Scrapper (Cars wasted: 50)",
                true,
                new AchievementInfo("Scrapper", "Cars wasted: 50")
            ),
            inventory.Owned!.Single(owned => owned.Id == item.Id)
        );

        // Another account cannot clear it.
        foreach (var (player, stillNew) in new[] { (bob, true), (alice, false) })
        {
            var seen = await player.Client.PostAsJsonAsync("/inventory/seen", new SeenItemsRequest([item.Id]));
            Assert.AreEqual(HttpStatusCode.NoContent, seen.StatusCode);
            Assert.AreEqual(stillNew, (await InventoryAsync(alice)).Owned!.Single(owned => owned.Id == item.Id).New);
        }
    }

    [TestMethod]
    public async Task Achievements_ListProgressAndGoals()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var bob = await RegisterAsync(factory, "bobby");
        await ReportAsync(factory, "a", alice.Id, bob.Id, eligible: false, winnerKills: 60);

        async Task<Dictionary<string, AchievementEntry>> Read(Player player) => (await player.Client.GetFromJsonAsync(
            "/inventory/achievements",
            InventoryJsonContext.Default.AchievementsResponse
        ))!.Entries.ToDictionary(entry => entry.Item.Name);

        var mine = await Read(alice);
        Assert.IsTrue(mine["Cold Fire"].Owned);
        Assert.IsNotNull(mine["Cold Fire"].UnlockedAt);
        Assert.AreEqual(50, mine["Cold Fire"].Progress);
        Assert.AreEqual(60, mine["Toxic Fire"].Progress);
        Assert.AreEqual(500, mine["Toxic Fire"].Threshold);
        Assert.AreEqual("Cars wasted: 500", mine["Toxic Fire"].Goal);
        Assert.IsFalse(mine["Toxic Fire"].Owned);
        Assert.IsNull(mine["Toxic Fire"].UnlockedAt);
        Assert.AreEqual(0, (await Read(bob))["Toxic Fire"].Progress);

        using var anonymous = factory.CreateClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/inventory/achievements")).StatusCode);
    }

    [TestMethod]
    public async Task CustomRarity_AppliesToShopPurchaseAndInventory()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var id = await OnlyDropAsync(factory);
        await InventoryAsync(alice);
        await WithDb(
            factory,
            async db =>
            {
                db.CosmeticRarities.Add(new CosmeticRarity
            {
                Id = "tier-test", Name = "Mythic", Color = 0xDC3456, SortOrder = 8,
                Price = 321, Weight = 4, DuplicatePoints = 17
            });
                (await db.CosmeticItems.SingleAsync(item => item.Id == id)).Rarity = "tier-test";
                (await db.CosmeticAccounts.SingleAsync(account => account.UserId == alice.Id)).MadnessPoints = 400;

                return await db.SaveChangesAsync();
            }
        );

        var shop = await alice.Client.GetFromJsonAsync("/inventory/shop", InventoryJsonContext.Default.ShopResponse);
        var entry = shop!.Entries.Single(e => e.Item.Id == id);
        Assert.AreEqual(321, entry.Price);
        Assert.AreEqual(new RarityInfo("Mythic", 0xDC3456, 8), entry.Item.Tier);
        using var purchase = await alice.Client.PostAsync($"/inventory/shop/{id}/buy", null);
        Assert.AreEqual(HttpStatusCode.OK, purchase.StatusCode);
        var inventory = await InventoryAsync(alice);
        Assert.AreEqual(79, inventory.MadnessPoints);
        Assert.AreEqual(entry.Item.Tier, inventory.Items.Single(item => item.Id == id).Tier);
    }

    [TestMethod]
    public async Task Shop_SellsOnceAndOnlyWithEnoughPoints()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var flake = await OnlyDropAsync(factory);
        await InventoryAsync(alice);
        var url = $"/inventory/shop/{flake}/buy";

        Assert.AreEqual(HttpStatusCode.Conflict, (await alice.Client.PostAsync(url, null)).StatusCode);
        Assert.IsEmpty((await InventoryAsync(alice)).Items);

        await WithDb(
            factory,
            db => db.CosmeticAccounts.Where(a => a.UserId == alice.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.MadnessPoints, 1500))
        );

        Assert.AreEqual(HttpStatusCode.OK, (await alice.Client.PostAsync(url, null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await alice.Client.PostAsync(url, null)).StatusCode);
        var inventory = await InventoryAsync(alice);
        Assert.AreEqual(900, inventory.MadnessPoints);
        Assert.HasCount(1, inventory.Items);
    }

    [TestMethod]
    public async Task Shop_ListsDonatorItems_WithoutSellingThem()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        await InventoryAsync(alice);
        await WithDb(
            factory,
            db => db.CosmeticAccounts.Where(a => a.UserId == alice.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.MadnessPoints, 100_000))
        );

        async Task<ShopEntry[]> Donator() => (await alice.Client.GetFromJsonAsync(
            "/inventory/shop",
            InventoryJsonContext.Default.ShopResponse
        ))!.Entries.Where(e => e.Donator).ToArray();

        var listed = await Donator();
        Assert.IsNotEmpty(listed);
        Assert.IsTrue(listed.All(e => !e.Owned));

        var buy = await alice.Client.PostAsync($"/inventory/shop/{listed[0].Item.Id}/buy", null);
        Assert.AreEqual(HttpStatusCode.NotFound, buy.StatusCode);
        Assert.IsEmpty((await InventoryAsync(alice)).Items);

        await WithDb(
            factory,
            db => db.CosmeticAccounts.Where(a => a.UserId == alice.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Supporter, true))
        );
        Assert.IsTrue((await Donator()).All(e => e.Owned));
    }

    private static Task<HttpResponseMessage> DonateAsync(
        HttpClient client,
        string token,
        string transaction,
        string message
    ) => client.PostAsync(
        "/kofi",
        new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["data"] = JsonSerializer.Serialize(
                    new { verification_token = token, kofi_transaction_id = transaction, message, from_name = "x" }
                )
            }
        )
    );

    [TestMethod]
    public async Task Kofi_ChecksTheToken_MatchesTheCode_AndRecordsATransactionOnce()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var code = (await InventoryAsync(alice)).SupporterCode;
        using var kofi = factory.CreateClient();

        var refused = await DonateAsync(kofi, "wrong", "t1", code);
        Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.IsFalse((await InventoryAsync(alice)).Supporter);

        for (var i = 0; i < 2; i++)
        {
            var response = await DonateAsync(kofi, CosmeticArchiveAppFactory.KofiToken, "t1", "for " + code.ToLowerInvariant());
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }

        var inventory = await InventoryAsync(alice);
        Assert.IsTrue(inventory.Supporter);
        Assert.IsTrue(inventory.Items.Any(i => i.Name == "Rainbow Trail"));
        Assert.AreEqual(1, await WithDb(factory, db => db.Donations.CountAsync()));
    }

    [TestMethod]
    public async Task Entitlements_RequireATrustedSignatureForThatExactPath()
    {
        using var factory = new CosmeticArchiveAppFactory();
        var alice = await RegisterAsync(factory, "alice");
        var path = $"/inventory/account/{alice.Id}";

        async Task<HttpStatusCode> Get(string? signedPath)
        {
            using var client = factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (signedPath is not null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(
                    HmacAuth.SignWithNonce(
                        "GET",
                        signedPath,
                        [],
                        TrustedArchiveAppFactory.KeyId,
                        TrustedArchiveAppFactory.Secret,
                        Guid.NewGuid().ToString("N")
                    )
                );

            return (await client.SendAsync(request)).StatusCode;
        }

        Assert.AreEqual(HttpStatusCode.Unauthorized, await Get(null));
        Assert.AreEqual(HttpStatusCode.Unauthorized, await Get("/inventory/account/999"));
        // A player's own session is not a server key.
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await alice.Client.GetAsync(path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, await Get(path));
    }

    [TestMethod]
    public void Replay_IsOnlyRewrittenWhenItWearsSomethingUnowned()
    {
        var replay = GameplayKeyFixtures.Replay(GameplayKeyFixtures.Stage(), GameplayKeyFixtures.Car());
        var loaded = NFMWorldLibrary.Files.SavedTimeTrial.Load(replay)!;
        loaded.Cosmetics = new CarCosmetics { SkidMarks = true };
        var wearing = loaded.ToBytes();

        var owned = new CosmeticItem(1, "Skid", CosmeticKind.SkidMarks, "", [0], false, ItemRarity.Common);
        var restricted = ReplayCosmetics.Restrict(wearing, []);

        Assert.IsNotNull(restricted);
        Assert.IsFalse(NFMWorldLibrary.Files.SavedTimeTrial.Load(restricted)!.Cosmetics!.SkidMarks);
        Assert.IsNull(ReplayCosmetics.Restrict(restricted, []));
        Assert.IsTrue(
            NFMWorldLibrary.Files.SavedTimeTrial.Load(ReplayCosmetics.Restrict(wearing, [owned]) ?? wearing)!
                .Cosmetics!.SkidMarks
        );
    }
}
