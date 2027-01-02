using System.Net;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass, DoNotParallelize]
public class ArchiveSkinTests
{
    private const string Wheels = """
                                  w(-39,2,72,11,17,20)
                                  w(39,2,72,11,-17,20)
                                  w(-39,2,-84,0,21,25)
                                  w(39,2,-84,0,-21,25)
                                  """;

    private const string SkinWheels = """
                                      w(-39,2,72,11,17,30)
                                      w(39,2,72,11,-17,30)
                                      w(-39,2,-84,0,17,30)
                                      w(39,2,-84,0,-17,30)
                                      """;

    static ArchiveSkinTests()
    {
        ContentCache.MountAt(Path.Combine(Path.GetTempPath(), "nfmw-content-cache-tests"));
    }

    [TestInitialize]
    public void MountData() => TheVFS.VFS.MountDirectory(AppContext.BaseDirectory);

    [TestMethod]
    public void AssetKind_SkinHasItsOwnArchiveAndRadpackKind()
    {
        Assert.AreEqual((byte)9, (byte)AssetKind.Skin);
        Assert.AreEqual((byte)9, AssetKinds.Skin);
        Assert.AreEqual("Skin", AssetKinds.Name(AssetKinds.Skin));
        Assert.IsTrue(AssetKinds.TryParseName("skin", out var parsed));
        Assert.AreEqual(AssetKinds.Skin, parsed);

        Assert.AreEqual(RadpackType.Skin, AssetKinds.ToRadpackType(AssetKind.Skin));
        Assert.AreEqual(AssetKinds.Skin, AssetKinds.FromRadpackType(RadpackType.Skin));
        Assert.AreEqual((byte)9, (byte)RadpackType.Skin);

        Assert.IsTrue(AssetKinds.IsPublishable(AssetKinds.Skin));
        Assert.IsTrue(AssetKinds.IsLegacyRadKind(AssetKinds.Skin));
        Assert.IsTrue(AssetKinds.IsUploadExtensionAllowed(AssetKinds.Skin, ".rad"));
        Assert.IsTrue(AssetKinds.IsUploadExtensionAllowed(AssetKinds.Skin, ".radpack"));
    }

    [TestMethod]
    public void SkinRadpack_RoundTripsAndCannotBeReadAsAnotherModelKind()
    {
        var bytes = StockCatalog.PackageModel(AssetKind.Skin, "test-skin", Art());

        var asset = RadpackReader.Read(
            bytes,
            "test-skin",
            RadpackType.Skin,
            RadpackLimits.MaxCompressedBytes,
            RadpackLimits.MaxDecompressedBytes
        );

        Assert.IsInstanceOfType<RadpackRad3d>(asset);

        Assert.ThrowsExactly<InvalidDataException>(
            () => RadpackReader.Read(
                bytes,
                "test-skin",
                RadpackType.Wheel,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            )
        );
    }

    [TestMethod]
    public void SkinModelValidator_RejectsArtThatWouldBreakTheRenderer()
    {
        Assert.IsNull(SkinModelValidator.Validate(Art()));
        Assert.IsNotNull(SkinModelValidator.Validate(Art(wheels: "")));

        var badPoly = RadParser.ParseRad(
            $"<p>\nc(10,10,10)\np(200000,0,0)\np(0,10,0)\np(0,0,10)\n</p>\n{Wheels}\n"
        );
        Assert.IsNotNull(SkinModelValidator.Validate(badPoly));

        var noPolys = RadParser.ParseRad(Wheels);
        Assert.IsNotNull(SkinModelValidator.Validate(noPolys));

        var badRims = Art();
        badRims.Rims = new Rad3dRimsDef(new Color3(120, 120, 120), float.NaN, 30);
        Assert.IsNotNull(SkinModelValidator.Validate(badRims));
    }

    [TestMethod]
    public void ContentCache_AcceptsValidSkinRadpacksAndRefusesUnusableOnes()
    {
        var good = StockCatalog.PackageModel(AssetKind.Skin, "good-skin", Art());
        var bad = StockCatalog.PackageModel(AssetKind.Skin, "bad-skin", Art(wheels: ""));

        Assert.IsTrue(ContentCache.TryDecode(good, ContentHashes.OfAsset(good), RadpackType.Skin, out var error), error);
        Assert.IsFalse(ContentCache.TryDecode(bad, ContentHashes.OfAsset(bad), RadpackType.Skin, out error));
        StringAssert.Contains(error, "four wheels");
    }

    [TestMethod]
    public async Task PrepareAsync_WithSkinKind_CachesAValidatedSkin()
    {
        var bytes = StockCatalog.PackageModel(AssetKind.Skin, "prepared-" + Guid.NewGuid().ToString("N"), Art());
        var hash = ContentHashes.OfAsset(bytes);
        using var client = new ArchiveContentClient(
            "https://archive.example/",
            new HttpClient(new FakeHandler(bytes))
        );
        var reference = RadpackReader.ArchivePrefix + hash;

        var result = await ContentCache.PrepareAsync(client, reference, AssetKind.Skin, CancellationToken.None);

        Assert.IsTrue(result.Ok, result.Error);
        Assert.IsTrue(ContentCache.IsPrepared(reference));
        Assert.IsNotNull(RadpackReader.TryRead(ContentCache.PathForHash(reference), RadpackType.Skin, out var error), error);

        var skinned = CarSkins.Resolve(Stock(), reference);
        Assert.AreEqual(900f, skinned.Polys[0].Points[0].X);
    }

    [TestMethod]
    public void Resolve_ArchiveSkin_ChangesLooksButKeepsGameplayIdentityAndPhysics()
    {
        var stock = Stock();
        var stockWheels = stock.Wheels.ToArray();
        var radius = stock.MaxRadius;
        var key = GameplayIdentity.Model(stock);
        var art = Art(wheels: SkinWheels);
        var skinId = Publish(art);

        Assert.IsTrue(CarSkins.IsArchiveSkin(skinId));

        var skinned = CarSkins.Resolve(stock, skinId);

        Assert.AreNotSame(stock, skinned);
        Assert.AreEqual(900f, skinned.Polys[0].Points[0].X);
        Assert.AreEqual(radius, skinned.MaxRadius);
        Assert.AreEqual(key, GameplayIdentity.Model(skinned));
        CollectionAssert.AreEqual(stockWheels, skinned.Wheels);
        CollectionAssert.AreEqual(art.Wheels, skinned.RenderWheels);

        var painted = CarPaint.CreateInstance(skinned, [new Color3(200, 30, 40)]);
        Assert.AreEqual(radius, painted.MaxRadius);
        Assert.AreEqual(key, GameplayIdentity.Model(painted));

        var car = new BackendCar(skinned, 0, 0, 0, true);
        var offset = CarSkins.GroundOffset(car);
        foreach (var wheel in car.Rad.RenderWheels)
            Assert.AreEqual(car.GroundAt, wheel.Ground + offset);
        CollectionAssert.AreEqual(stockWheels, car.CollisionWheels.ToArray());
    }

    [TestMethod]
    public void Resolve_ArchiveSkin_IsAppliedByCarPaint()
    {
        var stock = Stock();
        var skinId = Publish(Art());

        var instance = CarPaint.CreateInstance(stock, [new Color3(1, 2, 3)], skin: skinId);

        Assert.AreEqual(900f, instance.Polys[0].Points[0].X);
        Assert.AreEqual(stock.MaxRadius, instance.MaxRadius);
        Assert.AreEqual(GameplayIdentity.Model(stock), GameplayIdentity.Model(instance));
    }

    [TestMethod]
    public void Resolve_MissingArchiveSkin_LeavesTheCarAloneUntilItArrives()
    {
        var stock = Stock();
        var skinId = RadpackReader.ArchivePrefix + new string('1', 64);

        Assert.AreSame(stock, CarSkins.Resolve(stock, skinId));

        var art = Art();

        Assert.IsTrue(CarSkins.Preload(skinId, art));
        Assert.AreEqual(900f, CarSkins.Resolve(stock, skinId).Polys[0].Points[0].X);
    }

    [TestMethod]
    public void Resolve_UnusableArchiveSkin_IsIgnoredAndPreloadRefusesIt()
    {
        var stock = Stock();
        var invalidId = Publish(Art(wheels: ""));

        Assert.IsNull(CarSkins.ReadArchive(invalidId));
        Assert.AreSame(stock, CarSkins.Resolve(stock, invalidId));
        Assert.IsFalse(CarSkins.Preload(RadpackReader.ArchivePrefix + new string('2', 64), Art(wheels: "")));
    }

    [TestMethod]
    public void Replay_RecordsStockBodyAndDressesItWithTheArchiveSkin()
    {
        const string id = "nfmm/king";
        var stock = RadParser.ParseRad(TheVFS.VFS.ReadAllText("data/models/nfmm/cars/king.rad"), id);
        var skinId = Publish(Art());
        var chosen = new Color3(200, 30, 40);
        var hadPrevious = BackendGameSparker.dynamic_models.TryGetValue(id, out var previous);
        BackendGameSparker.dynamic_models[id] = (0, stock);

        try
        {
            var player = new ClientSidePlayerInfo("Tester", id, new Color3(255, 0, 0), false, true)
            {
                CarColors = [chosen],
                Cosmetics = new CarCosmetics { Skin = skinId }
            };
            var car = new BackendCar(player, 0, 0, 0);
            Assert.AreEqual(900f, car.Rad.Polys[0].Points[0].X);

            var recorded = CarSkins.Recorded(car);
            Assert.AreEqual(GameplayIdentity.Model(stock), GameplayIdentity.Model(recorded));
            Assert.IsFalse(recorded.Polys.Any(poly => poly.Points.Any(point => point.X >= 900)));

            var dressed = CarSkins.Dress(recorded, car.Cosmetics);
            Assert.AreEqual(900f, dressed.Polys[0].Points[0].X);
            Assert.AreEqual(GameplayIdentity.Model(stock), GameplayIdentity.Model(dressed));
            Assert.AreEqual(chosen, CarPaint.Slots(dressed).Single(slot => slot.Slot == 0).Color);
        }
        finally
        {
            if (hadPrevious)
                BackendGameSparker.dynamic_models[id] = previous;
            else
                BackendGameSparker.dynamic_models.Remove(id);
        }
    }

    [TestMethod]
    public void CarCosmetics_Normalize_AcceptsBundledNamesAndCanonicalArchiveIds()
    {
        var hash = new string('a', 64);

        Assert.AreEqual(
            RadpackReader.ArchivePrefix + hash,
            CarCosmetics.Normalize(new CarCosmetics { Skin = "ARCHIVE/" + hash.ToUpperInvariant() }).Skin
        );
        Assert.AreEqual("NFM 1", CarCosmetics.Normalize(new CarCosmetics { Skin = "NFM 1" }).Skin);
        Assert.IsNull(CarCosmetics.Normalize(new CarCosmetics { Skin = new string('x', 65) }).Skin);
        Assert.IsNull(CarCosmetics.Normalize(new CarCosmetics { Skin = RadpackReader.ArchivePrefix + new string('g', 64) }).Skin);
    }

    [TestMethod]
    public void Restrict_ArchiveSkin_NeedsItsCarScopedItem()
    {
        var skinId = RadpackReader.ArchivePrefix + new string('b', 64);
        var requested = new CarCosmetics { Skin = skinId };
        var item = new CosmeticItem(
            1,
            "Archive Skin",
            CosmeticKind.Skin,
            CosmeticEntitlements.SkinValue("nfmm/king", skinId),
            [],
            false,
            ItemRarity.Rare
        );

        Assert.AreEqual(skinId, CosmeticEntitlements.Restrict(requested, "nfmm/king", [item]).Skin);
        Assert.IsNull(CosmeticEntitlements.Restrict(requested, "nfmm/king", []).Skin);
        Assert.IsNull(CosmeticEntitlements.Restrict(requested, "nfmm/other", [item]).Skin);
        Assert.AreEqual(
            "nfmm/king|" + skinId,
            CosmeticEntitlements.SkinValue("NFMM/King", "ARCHIVE/" + new string('B', 64))
        );
    }

    [TestMethod]
    public void SavedTimeTrial_RoundTripsTheArchiveSkinIdentifier()
    {
        var skinId = RadpackReader.ArchivePrefix + new string('c', 64);
        var replay = new SavedTimeTrial("nfmm/king", "stage", null!, null!)
        {
            Cosmetics = new CarCosmetics { Skin = skinId }
        };

        var loaded = SavedTimeTrial.Load(replay.ToBytes())!;

        Assert.AreEqual(skinId, loaded.Cosmetics!.Skin);
    }

    private static Rad3d Stock()
        => RadParser.ParseRad(
            $"""
             <p>
             c(10,20,30)
             p(100,0,0)
             p(0,50,0)
             p(0,0,50)
             </p>
             {Wheels}
             """,
            "nfmm/test"
        );

    private static Rad3d Art(int size = 900, string? wheels = null)
        => RadParser.ParseRad(
            $"1stColor(200,30,40)\n<p>\nc(200,30,40)\np({size},0,0)\np(0,{size / 2},0)\np(0,0,{size / 2})\n</p>\n{wheels ?? Wheels}\n",
            "test-skin"
        );

    private static string Publish(Rad3d art)
    {
        var bytes = StockCatalog.PackageModel(AssetKind.Skin, "skin-" + Guid.NewGuid().ToString("N"), art);
        var hash = ContentHashes.OfAsset(bytes);
        File.WriteAllBytes(Path.Combine(ContentCache.Root!, hash), bytes);

        return RadpackReader.ArchivePrefix + hash;
    }

    private sealed class FakeHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
