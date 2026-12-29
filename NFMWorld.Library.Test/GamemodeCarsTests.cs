using NFMWorldLibrary;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

/// <summary>Archive cars in gamemodes that hand cars out.</summary>
[TestClass]
[DoNotParallelize]
public class GamemodeCarsTests
{
    private const string Hunters = "nfmm/drmonster,nfmm/policecops";
    private const string ListId = "0123456789abcdef0123456789abcdef";

    private readonly List<string> _added = [];

    [ClassInitialize]
    public static void Load(TestContext context) => StockModels.EnsureLoaded(context);

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var id in _added)
            BackendGameSparker.dynamic_models.Remove(id);
        MultiplayerCarLists.Replace([]);
    }

    /// <summary>A downloaded car with a shipped car's stats, optionally changed.</summary>
    private string Archive(int number, string like, Func<CarStats, CarStats>? change = null)
    {
        var id = "archive/" + number.ToString("x64");
        var source = BackendGameSparker.GetCar("nfmm/" + like).Rad!;
        var stats = change is null ? source.Stats : change(source.Stats);
        var car = new Rad3d([], stats, source.Wheels, null, [], source.Polys, false, [], id);
        BackendGameSparker.dynamic_models.Add(id, (0, car));
        _added.Add(id);

        return id;
    }

    private static MatchGameplayInfo Match(string gamemode, params string[] cars) => new()
    {
        StageName = "nfm2/1_introductory",
        Gamemode = gamemode,
        Parameters = new() { [MultiplayerCarRestriction.RuleName] = MultiplayerCarLists.RestrictionId(ListId) },
        Players = cars.Select((car, slot) => (car, slot)).ToDictionary(
            entry => (byte)entry.slot,
            entry => new ServerSidePlayerInfo
            {
                Id = Guid.NewGuid(), PlayerName = $"P{entry.slot}", CarName = entry.car, Color = new Color3(255, 0, 0)
            }
        )
    };

    [TestMethod]
    public void OwnArchiveCar_IsKeptOnlyWhenItsStatsSuitTheRole()
    {
        var hunter = Archive(1, "drmonster", stats => stats with { Swits = new Int3(70, 210, 288) });
        var weak = Archive(2, "nimi");
        var overpowered = Archive(3, "drmonster", stats => stats with { Swits = new Int3(70, 210, 600) });
        var missing = "archive/" + new string('f', 64);

        Assert.AreEqual(hunter, GamemodeCars.Pick(Hunters, hunter));
        foreach (var car in new[] { weak, overpowered, missing, "nfmm/radicalone" })
            CollectionAssert.Contains(Hunters.Split(','), GamemodeCars.Pick(Hunters, car));
        Assert.AreEqual(weak, GamemodeCars.Pick(GamemodeCars.Any, weak));
    }

    [TestMethod]
    public void CarList_OffersItsMostSimilarCars_EvenWhenAllOfThemAreFaster()
    {
        // Every shipped car, twice as fast.
        var names = BackendGameSparker.cars[Collection.NFMM].Select(car => car.FileName["nfmm/".Length..]).ToArray();
        var ids = names.Select((name, index) => Archive(
                index + 1,
                name,
                stats => stats with { Swits = new Int3(stats.Swits.X * 2, stats.Swits.Y * 2, stats.Swits.Z * 2) }
            )
        ).ToArray();
        var offered = string.Join(',', ids);
        string Id(string name) => ids[Array.IndexOf(names, name)];

        var picked = Enumerable.Range(0, 200).Select(_ => GamemodeCars.Pick(Hunters, "nfmm/nimi", offered)).ToHashSet();
        Assert.Contains(Id("drmonster"), picked);
        Assert.Contains(Id("policecops"), picked);
        Assert.IsTrue(picked.All(ids.Contains), "only cars from the list");
        foreach (var unlike in new[] { "nimi", "formula7", "masheen", "2000tornados" })
            Assert.DoesNotContain(Id(unlike), picked);

        Assert.AreEqual(Id("drmonster"), GamemodeCars.Pick(Hunters, Id("drmonster"), offered), "it suits, so it is kept");
        Assert.AreEqual(Id("nimi"), GamemodeCars.Pick(Hunters, "nfmm/king", Id("nimi")), "a list of one has no choice");
        Assert.HasCount(ids.Length, GamemodeCars.Rated(offered));
    }

    private static GamemodeSummary Summary(string gamemode) => GamemodeInfo.ReadSummary(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "gamemodes", gamemode, "gamemode.dll"))
    );

    [TestMethod]
    public async Task CarPicker_ShowsOnlyCarsThatSuitARole()
    {
        var suits = Archive(1, "nimi");
        var unlike = Archive(2, "masheen");
        var downloaded = "archive/" + new string('d', 64);
        var broken = "archive/" + new string('e', 64);
        var filter = RoleCarFilter.Create(
            Summary(DefaultGamemodes.Escort),
            null,
            (id, _) => id == downloaded
                ? Task.FromResult(BackendGameSparker.GetCar("nfmm/audir8").Rad)
                : throw new InvalidDataException("gone")
        )!;

        Assert.IsTrue(filter.Allows("nfmm/nimi"), "an escorted car");
        Assert.IsTrue(filter.Allows("nfmm/audir8"), "an escort");
        Assert.IsFalse(filter.Allows("nfmm/masheen"));
        Assert.IsFalse(filter.Allows("nfmm/radicalone"));
        CollectionAssert.AreEquivalent(
            new[] { suits, downloaded },
            (await filter.FilterAsync([suits, unlike, downloaded, broken], CancellationToken.None)).ToArray()
        );
        Assert.IsFalse(filter.Allows(unlike), "remembered");

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => filter.FilterAsync(["archive/" + new string('9', 64)], cancelled.Token)
        );
    }

    [TestMethod]
    public async Task CarPicker_ComparesAListWithItself()
    {
        var ids = BackendGameSparker.cars[Collection.NFMM].Select((car, index) => Archive(
                index + 1,
                car.FileName["nfmm/".Length..],
                stats => stats with { Swits = new Int3(stats.Swits.X * 2, stats.Swits.Y * 2, stats.Swits.Z * 2) }
            )
        ).ToArray();
        MultiplayerCarLists.Replace([new MultiplayerCarList(ListId, "Fast", ids)]);
        var filter = RoleCarFilter.Create(
            Summary(DefaultGamemodes.Escort),
            MultiplayerCarRestriction.Find(MultiplayerCarLists.RestrictionId(ListId)),
            (_, _) => Task.FromResult<Rad3d?>(null)
        )!;

        Assert.IsTrue(ids.All(filter.Allows), "nothing is hidden before the list was compared");
        var shown = await filter.FilterAsync(ids, CancellationToken.None);

        string Id(string name) => ids[BackendGameSparker.cars[Collection.NFMM].ToList().FindIndex(
            car => car.FileName == "nfmm/" + name
        )];

        Assert.Contains(Id("nimi"), shown);
        Assert.Contains(Id("audir8"), shown);
        Assert.DoesNotContain(Id("masheen"), shown);
        Assert.IsFalse(filter.Allows(Id("masheen")));
    }

    [TestMethod]
    public void CarPicker_HidesNothingWhenARoleTakesAnyCarOrNoneIsLeft()
    {
        static Task<Rad3d?> Read(string id, CancellationToken ct) => Task.FromResult<Rad3d?>(null);

        Assert.IsNull(RoleCarFilter.Create(Summary(DefaultGamemodes.PvP), null, Read));
        Assert.IsNull(RoleCarFilter.Create(Summary(DefaultGamemodes.Gauntlet), null, Read), "racers bring what they like");

        var hunter = RoleCarFilter.ForRoles(Summary(DefaultGamemodes.Gauntlet), null, Read).Single();
        Assert.AreEqual("Hunter", hunter.Role);
        Assert.IsTrue(hunter.Filter.Allows("nfmm/drmonster"));
        Assert.IsFalse(hunter.Filter.Allows("nfmm/nimi"));
        CollectionAssert.AreEqual(
            new[] { "Escorted car", "Escorts" },
            RoleCarFilter.ForRoles(Summary(DefaultGamemodes.Escort), null, Read).Select(role => role.Role).ToArray()
        );
        Assert.IsEmpty(RoleCarFilter.ForRoles(Summary(DefaultGamemodes.RandomRaces), null, Read), "one role for everybody");

        var classB = RoleCarFilter.Create(Summary(DefaultGamemodes.Escort), MultiplayerCarRestriction.Find("nfmm-b"), Read);
        Assert.IsNotNull(classB);
        Assert.IsTrue(MultiplayerCarRestriction.Find("nfmm-b")!.Allows(classB.FirstShipped()));

        var masheens = new GamemodeSummary("", [new GamemodeCarRole("All", "nfmm/masheen", "")]);
        Assert.IsNull(RoleCarFilter.Create(masheens, MultiplayerCarRestriction.Find("nfmm-c"), Read));
    }

    [TestMethod]
    public void CarPool_IsDrawnFromTheListAndDownloadedByEveryone()
    {
        var members = Enumerable.Range(1, 40).Select(number => "archive/" + number.ToString("x64")).ToArray();
        MultiplayerCarLists.Replace([new MultiplayerCarList(ListId, "Elo S", members)]);
        var match = Match(DefaultGamemodes.Gauntlet, members[30], members[31]);
        match.Parameters[CarPoolRule.RuleName] = "archive/" + new string('e', 64);

        CarPoolRule.Draw(match);

        var pool = CarPoolRule.Read(match.Parameters);
        Assert.HasCount(CarPoolRule.MaxCars, pool);
        CollectionAssert.IsSubsetOf(pool, members);
        CollectionAssert.IsSubsetOf(new[] { members[30], members[31] }, pool);
        Assert.IsNull(MultiplayerContentPolicy.ValidateMatch(match));
        CollectionAssert.AreEquivalent(
            pool,
            MultiplayerContentPolicy.RequiredArchiveContent(match).Select(item => item.Id).ToArray()
        );

        match.Parameters[CarPoolRule.RuleName] += ",archive/" + new string('e', 64);
        Assert.IsNotNull(MultiplayerContentPolicy.ValidateMatch(match), "a car outside the list");

        match = Match(DefaultGamemodes.Gauntlet, members[0]);
        match.Parameters[MultiplayerCarRestriction.RuleName] = "all";
        CarPoolRule.Draw(match);
        Assert.IsEmpty(CarPoolRule.Read(match.Parameters), "no list, no pool");
    }

    [TestMethod]
    public void Lobby_DropsAClientsCarPool()
    {
        var players = new PlayerRegistry();
        players.GetOrAdd(1, ClientState.Connected);
        var session = new SessionManager(null!, players).CreateSession(
            1,
            "nfm2/1_introductory",
            4,
            DefaultGamemodes.Gauntlet,
            new() { [CarPoolRule.RuleName] = "nfmm/masheen" }
        )!;

        Assert.IsFalse(session.GamemodeParameters.ContainsKey(CarPoolRule.RuleName));
        Assert.IsTrue(session.GamemodeInfo.HandsOutCars);
    }

    [TestMethod]
    public void RandomRaces_StartsWhateverCarThePlayersHave()
    {
        var players = new PlayerRegistry();
        var player = players.GetOrAdd(1, ClientState.Connected);
        player.Vehicle = "nfmm/nimi";
        var sessions = new SessionManager(null!, players);

        bool Ready(string gamemode, out ServerSidePlayerInfo entry)
        {
            var session = sessions.CreateSession(
                1,
                "nfm2/1_introductory",
                4,
                gamemode,
                new() { [MultiplayerCarRestriction.RuleName] = "nfmm-a" }
            )!;
            entry = SessionManager.RosterEntry(session, 0, player);

            return sessions.SetPlayerReady(1, session.Id, true, session.ReadyRevision);
        }

        Assert.IsFalse(Ready(DefaultGamemodes.Knockout, out var entry), "a class C car in a class A game");
        Assert.AreEqual("nfmm/nimi", entry.CarName);
        Assert.IsTrue(Ready(DefaultGamemodes.RandomRaces, out entry));
        Assert.IsTrue(MultiplayerCarRestriction.Find("nfmm-a")!.Allows(entry.CarName));
    }

    [TestMethod]
    [DataRow(DefaultGamemodes.Gauntlet)]
    [DataRow(DefaultGamemodes.Escort)]
    [DataRow(DefaultGamemodes.Zombie)]
    [DataRow(DefaultGamemodes.Juggernaut)]
    [DataRow(DefaultGamemodes.RandomRaces)]
    public void RoleGamemodes_HandOutListCars(string gamemode)
    {
        var ids = new[] { "drmonster", "nimi", "radicalone", "policecops", "king", "formula7" }.Select(
            (name, index) => Archive(index + 1, name)
        )
            .ToArray();

        var cars = MatchGamemodeTests.AssignedCars(gamemode, 4, ids[2], (CarPoolRule.RuleName, string.Join(',', ids)));

        Assert.HasCount(4, cars);
        Assert.IsTrue(cars.All(ids.Contains), string.Join(", ", cars));
    }
}
