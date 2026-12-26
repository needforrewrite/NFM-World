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

    private static MemberInfo[] SerializedMemberInfos(Type type)
        => [.. type.GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Where(member => member is FieldInfo or PropertyInfo)
            .Where(member => member.GetCustomAttribute<TightPackOrderAttribute>() is not null)];

    private static Type MemberType(MemberInfo member)
        => member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;

    // The element type of a collection or nullable member, or the type itself.
    private static Type ElementType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type.IsArray)
            return type.GetElementType()!;

        if (type != typeof(string))
            foreach (var contract in type.GetInterfaces().Prepend(type))
                if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    return contract.GetGenericArguments()[0];

        return type;
    }

    // Every type the key walks: from a stage and a model, through each member marked [AffectsGameplay].
    private static HashSet<Type> WalkedTypes()
    {
        var seen = new HashSet<Type>();
        var pending = new Queue<Type>([typeof(StageLoader), typeof(Rad3d)]);

        while (pending.TryDequeue(out var type))
        {
            if (!seen.Add(type))
                continue;

            foreach (var member in SerializedMemberInfos(type).Where(
                m => m.GetCustomAttribute<AffectsGameplayAttribute>() is not null
            ))
            {
                var next = ElementType(MemberType(member));

                if (SerializedMemberInfos(next).Length > 0)
                    pending.Enqueue(next);
            }
        }

        return seen;
    }

    [TestMethod]
    public void EverySerializedMemberOfAWalkedType_SaysWhetherTheSimulationReadsIt()
    {
        var walked = WalkedTypes();

        foreach (var type in walked)

        foreach (var member in SerializedMemberInfos(type))
        {
            var affects = member.GetCustomAttribute<AffectsGameplayAttribute>() is not null;
            var noEffect = member.GetCustomAttribute<NoGameplayEffectAttribute>() is not null;

            Assert.AreNotEqual(
                affects,
                noEffect,
                $"{type.Name}.{member.Name} needs exactly one of [AffectsGameplay] (the simulation reads it) or [NoGameplayEffect]."
            );
        }

        // The walk reaches the nested types the key depends on, and stays out of the cosmetic ones.
        foreach (var expected in new[]
                 {
                     typeof(CarStats), typeof(Rad3dWheelDef), typeof(Rad3dBoxDef), typeof(Rad3dCollisionMesh),
                     typeof(Rad3dCollisionHull), typeof(PiecePlacement), typeof(StagePhysics), typeof(StageStart),
                     typeof(StageWall)
                 })
            CollectionAssert.Contains(walked.ToArray(), expected, expected.Name);

        CollectionAssert.DoesNotContain(walked.ToArray(), typeof(Color3));
        CollectionAssert.DoesNotContain(walked.ToArray(), typeof(EnvironmentInstruction));
    }

    private sealed class ProbeV1
    {
        [TightPackOrder(0), AffectsGameplay] public int A { get; set; }
        [TightPackOrder(1), AffectsGameplay] public fix64 B { get; set; }
    }

    // The same data after a type gained members, renumbered and reordered, none of them marked yet.
    private sealed class ProbeV2
    {
        [TightPackOrder(7), AffectsGameplay] public fix64 B { get; set; }
        [TightPackOrder(3), AffectsGameplay] public int A { get; set; }
        [TightPackOrder(9)] public int Added { get; set; }
        [TightPackOrder(10), NoGameplayEffect] public string[] AddedList { get; set; } = [];
    }

    // The same type once its new members were marked as read.
    private sealed class ProbeV3
    {
        [TightPackOrder(7), AffectsGameplay] public fix64 B { get; set; }
        [TightPackOrder(3), AffectsGameplay] public int A { get; set; }
        [TightPackOrder(9), AffectsGameplay] public int Added { get; set; }
        [TightPackOrder(10), AffectsGameplay] public string[] AddedList { get; set; } = [];
        [TightPackOrder(11), AffectsGameplay] public bool AddedFlag { get; set; }
    }

    private sealed class ProbeUnmarked
    {
        [TightPackOrder(0)] public int A { get; set; }
    }

    [TestMethod]
    public void Writer_ReadsOnlyMarkedMembersByName()
    {
        var before = GameplayIdentity.HashOf(new ProbeV1 { A = 1, B = (fix64)2 });

        // Members that are unmarked or marked as no-effect never move the key, whatever they hold and however TightPack numbers them.
        Assert.AreEqual(before, GameplayIdentity.HashOf(new ProbeV2 { A = 1, B = (fix64)2 }));
        Assert.AreEqual(before, GameplayIdentity.HashOf(new ProbeV2 { A = 1, B = (fix64)2, Added = 5, AddedList = ["x"] }));
        Assert.AreNotEqual(before, GameplayIdentity.HashOf(new ProbeV1 { A = 2, B = (fix64)2 }));
    }

    [TestMethod]
    public void Writer_MarkingANewMemberChangesNoKeyUntilContentSetsIt()
    {
        var before = GameplayIdentity.HashOf(new ProbeV1 { A = 1, B = (fix64)2 });

        Assert.AreEqual(before, GameplayIdentity.HashOf(new ProbeV3 { A = 1, B = (fix64)2 }));
        Assert.AreNotEqual(before, GameplayIdentity.HashOf(new ProbeV3 { A = 1, B = (fix64)2, Added = 1 }));
        Assert.AreNotEqual(before, GameplayIdentity.HashOf(new ProbeV3 { A = 1, B = (fix64)2, AddedList = ["x"] }));
        Assert.AreNotEqual(before, GameplayIdentity.HashOf(new ProbeV3 { A = 1, B = (fix64)2, AddedFlag = true }));
    }

    [TestMethod]
    public void Writer_RefusesATypeWhoseMembersWereNeverMarked()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => GameplayIdentity.HashOf(new ProbeUnmarked { A = 1 }));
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
        Assert.AreEqual(key, GameplayIdentity.Stage(Stage(s => s.SpeedColors = true)));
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
        Assert.AreEqual("d43b7469d4be8cc52901860b6cd553d25c10b0489456361cd70960b89d41cf2f", GameplayIdentity.Model(Model()));
        Assert.AreEqual("78f5fe5047f2dd62a41ffe4b2fef4f8249aeff36f5a7df49436f0be9ff4d9f69", GameplayIdentity.Stage(Stage()));
    }
}
