using System.Reflection;
using NFMWorldLibrary;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using TightPack;
using f64Vector3 = FixedMathSharp.Vector3d;
using fix64 = FixedMathSharp.Fixed64;

namespace NFMWorld.Library.Test;

[TestClass]
public class GameplayIdentityTests
{
    private static Rad3d Model(Action<Rad3d>? edit = null)
    {
        var rad = new Rad3d(
            [new Color3(10, 20, 30)],
            CarStats.Default with { Name = "Test Car", Class = "A", Enginsignature = 2 },
            [new Rad3dWheelDef(new f64Vector3(10, 20, 30), 1, (fix64)8, (fix64)12, null)],
            null,
            [new Rad3dBoxDef(0, 0, new f64Vector3(10, 10, 10), default, SurfaceType.Road, 0, false, new Color3(1, 2, 3))],
            [],
            true,
            [],
            "test-car"
        );
        edit?.Invoke(rad);

        return rad;
    }

    private static StageLoader Stage(Action<StageLoader>? edit = null)
    {
        var stage = new StageLoader
        {
            Path = "nfm2/test", Name = "Test Stage", nlaps = 2, maxr = 5000, maxl = -5000, maxt = 6000, maxb = -6000
        };
        stage.pieces.Add(new PiecePlacement(PiecePlacementType.CollisionObject, Model(), new f64Vector3(1, 2, 3), default));
        edit?.Invoke(stage);

        return stage;
    }

    private static string[] SerializedMembers(Type type)
        => [.. type.GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Where(member => member is FieldInfo or PropertyInfo)
            .Where(member => member.GetCustomAttribute<TightPackOrderAttribute>() is not null)
            .Select(member => member.Name)];

    private static void AssertPartition(Type type, IEnumerable<string> gameplay, IEnumerable<string> cosmetic)
    {
        var listed = gameplay.Concat(cosmetic).ToArray();

        CollectionAssert.AreEquivalent(
            SerializedMembers(type),
            listed,
            $"{type.Name}: every serialized member must be classified as gameplay or cosmetic exactly once."
        );
    }

    [TestMethod]
    public void EverySerializedMember_IsClassified()
    {
        AssertPartition(typeof(StageLoader), StageLoader.GameplayMembers, StageLoader.CosmeticMembers.Select(m => m.Name));
        AssertPartition(typeof(Rad3d), GameplayIdentity.ModelGameplayMembers, GameplayIdentity.ModelCosmeticMembers);
        AssertPartition(
            typeof(PiecePlacement),
            SerializedMembers(typeof(PiecePlacement)).Except(GameplayIdentity.PlacementCosmeticMembers),
            GameplayIdentity.PlacementCosmeticMembers
        );
    }

    [TestMethod]
    public void CosmeticLists_NameRealMembers()
    {
        foreach (var name in GameplayIdentity.StatsCosmeticMembers)
            Assert.IsNotNull(typeof(CarStats).GetProperty(name), name);
        foreach (var name in GameplayIdentity.WheelCosmeticMembers)
            Assert.IsNotNull(typeof(Rad3dWheelDef).GetProperty(name), name);
        foreach (var name in GameplayIdentity.BoxCosmeticMembers)
            Assert.IsNotNull(typeof(Rad3dBoxDef).GetProperty(name), name);
    }

    [TestMethod]
    public void Model_IgnoresLooks()
    {
        var key = GameplayIdentity.Model(Model());

        Assert.AreEqual(key, GameplayIdentity.Model(Model(m => m.Colors = [new Color3(200, 0, 0)])));
        Assert.AreEqual(key, GameplayIdentity.Model(Model(m => m.CastsShadow = false)));
        Assert.AreEqual(key, GameplayIdentity.Model(Model(m => m.FileName = "renamed")));
        Assert.AreEqual(
            key,
            GameplayIdentity.Model(
                Model(m => m.Stats = m.Stats with
            {
                Name = "Other", Class = null, Enginsignature = 4
            }
            )
            )
        );
        Assert.AreEqual(key, GameplayIdentity.Model(Model(m => m.Wheels = [m.Wheels[0] with { Rims = new Rad3dRimsDef() }])));
        Assert.AreEqual(key, GameplayIdentity.Model(Model(m => m.Boxes = [m.Boxes[0] with { Color = new Color3(9, 9, 9) }])));
    }

    [TestMethod]
    public void Model_ChangesWithPhysics()
    {
        var key = GameplayIdentity.Model(Model());

        Assert.AreNotEqual(key, GameplayIdentity.Model(Model(m => m.Stats = m.Stats with { Grip = m.Stats.Grip + 1 })));
        Assert.AreNotEqual(key, GameplayIdentity.Model(Model(m => m.Wheels = [m.Wheels[0] with { Height = (fix64)13 }])));
        Assert.AreNotEqual(key, GameplayIdentity.Model(Model(m => m.Boxes = [m.Boxes[0] with { Damage = 5 }])));
        Assert.AreNotEqual(key, GameplayIdentity.Model(Model(m => m.RechargedStats = m.Stats)));
    }

    [TestMethod]
    public void Model_SurvivesRepackaging()
    {
        var rad = Model();
        var packed = StockCatalog.PackageModel(AssetKind.Car, "nfmm/test", rad);
        var read = (RadpackRad3d)RadpackReader.Read(
            packed,
            "nfmm/test",
            RadpackType.Car,
            RadpackLimits.MaxCompressedBytes,
            RadpackLimits.MaxDecompressedBytes
        );

        Assert.AreEqual(GameplayIdentity.Model(rad), GameplayIdentity.Model(read.Rad));
    }

    [TestMethod]
    public void Stage_IgnoresLooks()
    {
        var key = GameplayIdentity.Stage(Stage());

        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.Name = "Renamed")));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.musicPath = "rar1/lollybomb")));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.FogDensity = 40)));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.LightsOn = true)));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.DrawStars = true)));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.RainEnabled = true)));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.SnowColor = new Color3(255, 255, 255))));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.Description.Add("A briefing"))));
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.Physics = s.Physics with { NoArrow = true })));
        Assert.AreEqual(
            key,
            GameplayIdentity.Stage(
                Stage(s => s.pieces[0] = s.pieces[0] with
            {
                Object = Model(m => m.Colors = [])
            }
            )
            )
        );
    }

    [TestMethod]
    public void Stage_ChangesWithPlayability()
    {
        var key = GameplayIdentity.Stage(Stage());

        Assert.AreNotEqual(key, GameplayIdentity.Stage(Stage(s => s.nlaps = 3)));
        Assert.AreNotEqual(key, GameplayIdentity.Stage(Stage(s => s.maxr = 5001)));
        Assert.AreNotEqual(key, GameplayIdentity.Stage(Stage(s => s.Aerial = true)));
        Assert.AreNotEqual(key, GameplayIdentity.Stage(Stage(s => s.Physics = s.Physics with { Gravity = 2f })));
        Assert.AreNotEqual(key, GameplayIdentity.Stage(Stage(s => s.Starts.Add(new StageStart(StartAxis.X, 0, [100f])))));
        Assert.AreNotEqual(
            key,
            GameplayIdentity.Stage(
                Stage(s => s.pieces[0] = s.pieces[0] with
            {
                Position = new f64Vector3(1, 2, 4)
            }
            )
            )
        );
        Assert.AreNotEqual(key, GameplayIdentity.Stage(Stage(s => s.pieces.Add(s.pieces[0]))));
        Assert.AreNotEqual(
            key,
            GameplayIdentity.Stage(Stage(s => s.pieces[0] = s.pieces[0] with { Object = Model(m => m.Boxes = []) }))
        );
    }

    [TestMethod]
    public void Stage_SurvivesRepackaging()
    {
        var stage = Stage();
        var packed = StockCatalog.PackageStage("nfm2/test", stage);
        var read = (RadpackStage)RadpackReader.Read(
            packed,
            "nfm2/test",
            RadpackType.Track,
            RadpackLimits.MaxCompressedBytes,
            RadpackLimits.MaxDecompressedBytes
        );

        Assert.AreEqual(GameplayIdentity.Stage(stage), GameplayIdentity.Stage(read.Stage));
    }

    // Pinned so a serializer, formatter or numeric-parse change cannot move every leaderboard
    // unnoticed. Changing these on purpose splits all existing boards: bump GameplayIdentity.Version
    // alongside and say so in the commit.
    [TestMethod]
    public void Keys_ArePinned()
    {
        Assert.AreEqual("b19fee0ad11f1a96ed8f19480a5164c7c7e55a7d3b5bffb52f4a8aedfba154f8", GameplayIdentity.Model(Model()));
        Assert.AreEqual("ca95ea7b0c9af7a2446d36bdf5de7fb8313061c07d4ff2e1992b07227064b2af", GameplayIdentity.Stage(Stage()));
    }
}
