using System.Buffers.Binary;
using System.Runtime.InteropServices;
using FixedMathSharp;
using NFMWorldLibrary;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.FixedMath;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class TimeTrialRecordingTests
{
    private static readonly string Root =
        Path.Combine(Path.GetTempPath(), "nfmw-tt-recording", Guid.NewGuid().ToString("N"));

    static TimeTrialRecordingTests()
    {
        Directory.CreateDirectory(Root);
        TheVFS.VFS.MountWriteDestination(Root);
    }

    // Other test classes re-mount the process-wide write root.
    [TestInitialize]
    public void UseIsolatedRoot() => TheVFS.VFS.MountWriteDestination(Root);

    [TestMethod]
    [DataRow(10, 9, true)]
    [DataRow(10, 10, false)]
    [DataRow(10, 11, false)]
    [DataRow(10, 0, false)]
    [DataRow(0, 1, true)]
    [DataRow(0, 0, false)]
    public void FasterRecordingCanReplaceAGhostWithoutSplits(int bestTicks, int currentTicks, bool faster)
    {
        var best = Recording(bestTicks);
        var current = Recording(currentTicks);

        Assert.IsEmpty(best.Splits.SplitTimes);
        Assert.IsEmpty(current.Splits.SplitTimes);
        Assert.AreEqual(faster, current.IsFasterThan(best));
    }

    [TestMethod]
    public void ComparisonUsesGhostPlaybackLengthRatherThanWallClockSplits()
    {
        var best = Recording(10);
        best.RecordSplit(1000);
        var current = Recording(9);
        current.RecordSplit(1100);

        Assert.IsTrue(current.IsFasterThan(best));
        Assert.IsFalse(best.IsFasterThan(current));
    }

    [TestMethod]
    public void RecordingCarriesCameraAnglesForPlayback()
    {
        var car = new BackendCar(TestCar(), 0, 0, 0, false);
        car.CarPhysics.Cxz = (Fixed64)123.5;
        car.CarPhysics.StaticCameraXz = (Fixed64)(-45.25);
        car.WheelAngle = new f64Euler(
            f64AngleSingle.FromDegrees((Fixed64)12),
            f64AngleSingle.FromDegrees((Fixed64)34),
            f64AngleSingle.FromDegrees((Fixed64)56)
        );
        car.TurningWheelAngle = new f64Euler(
            f64AngleSingle.FromDegrees((Fixed64)78),
            f64AngleSingle.FromDegrees((Fixed64)90),
            f64AngleSingle.FromDegrees((Fixed64)12)
        );

        var recording = new SavedTimeTrial(
            "test/car",
            "test/stage",
            new StageLoader(),
            new Rad3d([], castsShadow: false, fileName: "test/car")
        );
        recording.RecordTick(car);
        recording.Save();

        var loaded = SavedTimeTrial.Load("test/car", "test/stage");
        Assert.IsNotNull(loaded);
        Assert.AreEqual(SavedTimeTrial.CURRENT_VERSION, loaded.Version);
        Assert.AreEqual(1, loaded.DemoData.Ticks.Count);

        // A replay drives the cameras off the recorded headings, so both have to survive the round
        // trip and land on the car when the frame is applied.
        var restored = new BackendCar(TestCar(), 0, 0, 0, false);
        loaded.DemoData.Ticks[0].ApplyToCar(restored);

        Assert.AreEqual(car.CarPhysics.Cxz, restored.CarPhysics.Cxz);
        Assert.AreEqual(car.CarPhysics.StaticCameraXz, restored.CarPhysics.StaticCameraXz);
        Assert.AreEqual(car.WheelAngle, restored.WheelAngle);
        Assert.AreEqual(car.TurningWheelAngle, restored.TurningWheelAngle);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void RecordingOmitsPackagedDataWithoutChangingTheRunningStage(bool audio, bool navigation)
    {
        var silent = Recording(3);
        silent.StageData!.musicPath = "custom/track.mod";
        var recording = Recording(3);
        var stage = recording.StageData!;
        stage.musicPath = "custom/track.mod";
        stage.EmbeddedMusic = audio ? new Dictionary<string, byte[]> { [stage.musicPath] = [1, 2, 3] } : null;
        stage.NavigationCache = navigation ? new NFMWorldLibrary.Navigation.NavCacheData() : null;
        var music = stage.EmbeddedMusic;
        var cache = stage.NavigationCache;

        CollectionAssert.AreEqual(silent.ToBytes(), recording.ToBytes());
        recording.Save();
        var loaded = SavedTimeTrial.Load("test/car", "test/stage")!;

        Assert.IsNull(loaded.StageData!.EmbeddedMusic);
        Assert.IsNull(loaded.StageData.NavigationCache);
        Assert.AreEqual("custom/track.mod", loaded.StageData.musicPath);
        Assert.AreEqual(3, loaded.TickCount);
        Assert.AreSame(stage, recording.StageData);
        Assert.AreSame(music, stage.EmbeddedMusic);
        Assert.AreSame(cache, stage.NavigationCache);
    }

    [TestMethod]
    public void LegacyRecordingsFromBothBitFlagsFormatsAreMigrated()
    {
        foreach (var fixture in new[] { LegacyFixtureWithDrowned, LegacyFixtureBeforeDrowned })
        {
            var recording = SavedTimeTrial.Load(Deflate.Compress(Convert.FromBase64String(fixture)));
            Assert.IsNotNull(recording);
            Assert.AreEqual(2, recording.DemoData.Ticks.Count);

            var frame = recording.DemoData.Ticks[0];
            Assert.AreEqual((Fixed64)11, frame.CarPosition.X);
            Assert.AreEqual((Fixed64)22, frame.CarPosition.Y);
            Assert.AreEqual((Fixed64)33, frame.CarPosition.Z);
            Assert.AreEqual((Fixed64)44, frame.Power);
            Assert.IsTrue(frame.TheBitFlags.Up);
            Assert.IsTrue(frame.TheBitFlags.Wasted);
            Assert.IsTrue(frame.TheBitFlags.Drowned);
            Assert.AreEqual((Fixed64)55, frame.CameraAngles.Cxz);
            Assert.AreEqual((Fixed64)(-66), frame.CameraAngles.StaticXz);
            Assert.AreEqual(default(f64Euler), frame.WheelAngle);
            Assert.AreEqual(default(f64Euler), frame.TurningWheelAngle);

            var second = recording.DemoData.Ticks[1];
            Assert.AreEqual((Fixed64)0, second.Power);
            Assert.IsFalse(second.TheBitFlags.Up);
        }
    }

    [TestMethod]
    public void LoadingLegacyFileRewritesItInTheCurrentFormat()
    {
        var path = "data/tts/legacy-migration-test.timetrial";
        TheVFS.VFS.WriteAllBytesAtomic(path, Deflate.Compress(Convert.FromBase64String(LegacyFixtureWithDrowned)));

        var loaded = SavedTimeTrial.Load(path);
        Assert.IsNotNull(loaded);
        Assert.AreEqual(2, loaded.DemoData.Ticks.Count);

        var rewritten = Deflate.Decompress(TheVFS.VFS.ReadAllBytes(path));
        Assert.IsNull(TimeTrialFormatMigration.ConvertIfNeeded(rewritten));
        Assert.AreEqual(17, loaded.Version);
        Assert.IsTrue(SavedTimeTrial.IsOutdated(17));
    }

    [TestMethod]
    public void CosmeticsAfterARecordingSurviveLoadingAndMigration()
    {
        var cosmetics = TightPackSerializer.Serialize(new CarCosmetics { SkidMarks = true });

        foreach (var fixture in new[] { LegacyFixtureWithDrowned, LegacyFixtureBeforeDrowned })
        {
            byte[] legacy = [.. Convert.FromBase64String(fixture), .. cosmetics];
            var migrated = SavedTimeTrial.Load(Deflate.Compress(legacy));
            Assert.IsTrue(migrated?.Cosmetics?.SkidMarks);

            var current = SavedTimeTrial.Load(migrated!.ToBytes());
            Assert.IsTrue(current?.Cosmetics?.SkidMarks);
            Assert.AreEqual(2, current!.DemoData.Ticks.Count);
        }
    }

    [TestMethod]
    public void EveryFieldOfAFrameSurvivesStorage()
    {
        var random = new System.Random(31);
        var recording = Recording(0);

        // Raw bytes, so a field the stored layout forgets shows up as a difference.
        for (var i = 0; i < 50; i++)
        {
            var frame = new CarFrame();
            random.NextBytes(MemoryMarshal.AsBytes(new Span<CarFrame>(ref frame)));
            recording.DemoData.Ticks.Add(frame);
        }

        recording.RecordSplit(1234);
        var loaded = SavedTimeTrial.Load(recording.ToBytes())!;

        CollectionAssert.AreEqual(
            TightPackSerializer.Serialize(recording.DemoData),
            TightPackSerializer.Serialize(loaded.DemoData)
        );
        Assert.AreEqual(1234, loaded.GetSplit(0));
        Assert.AreEqual("test/stage", loaded.StageName);
        Assert.AreEqual(recording.Digest(), loaded.Digest());
        Assert.HasCount(50, recording.DemoData.Ticks);
    }

    [TestMethod]
    public void DeflatedRecordingsStillLoadAndMatchTheirNewForm()
    {
        var body = TimeTrialFormatMigration.ConvertIfNeeded(Convert.FromBase64String(LegacyFixtureWithDrowned))!;
        var path = "data/tts/deflated-test.timetrial";
        TheVFS.VFS.WriteAllBytesAtomic(path, Deflate.Compress(body));

        foreach (var old in new[] { SavedTimeTrial.Load(Deflate.Compress(body))!, SavedTimeTrial.Load(path)! })
        {
            var current = SavedTimeTrial.Load(old.ToBytes())!;
            Assert.AreEqual(2, current.TickCount);
            Assert.AreEqual((Fixed64)11, current.DemoData.Ticks[0].CarPosition.X);
            Assert.AreEqual(old.Digest(), current.Digest());
        }
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(int.MaxValue)]
    [DataRow(5)]
    public void RecordingsWithAFalseLengthAreRefused(int length)
    {
        var bytes = Recording(3).ToBytes();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), length);

        Assert.ThrowsExactly<InvalidDataException>(() => SavedTimeTrial.Load(bytes));
    }

    [TestMethod]
    public void DamagedRecordingsOnDiskDoNotLoad()
    {
        var bytes = Recording(3).ToBytes();
        var path = "data/tts/damaged-test.timetrial";
        TheVFS.VFS.WriteAllBytesAtomic(path, bytes[..^5]);

        Assert.IsNull(SavedTimeTrial.Load(path));

        TheVFS.VFS.WriteAllBytesAtomic(path, bytes[..10]);
        Assert.IsNull(SavedTimeTrial.Load(path));
    }

    private const string LegacyFixtureWithDrowned = """
                                                    BwAMCAAAAHRlc3QvY2FyDgoAAAB0ZXN0L3N0YWdlxwQBxAQCAAAADQAAAAALAAAAAAAAABYAAAAAAAAAIQAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAsAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEwSAAAgAAAEAAAAA
                                                    AAAAAAAAAAABAAEAAAAANwAAAAAAAAC+////DQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                    AAAAAAAAAAAAAAAAAAAABgEEAAAAAAUBEQAAAJkCOQERDQAAAGRlZmF1bHRfc3RhZ2UCAwAEAAAAAAQAAAAACAAAAAAAAPA/CAAA
                                                    AAAAAPA/EAwAAABob2dhbiByZXdpc2gECgAAAAQAAAAABAAAAAAEAAAAAAQAAAAAAQABAAEAAQABAQEAAQABAAQAAAAABAAAAAAE
                                                    AAAAAARkAAAABAAAAAAEZAAAAAQAAAAAAQEBAQEALQoEAACAPwQAAIA/BAAAgD8EAACAPwQAAAAABAAAlkMEAACAPwQAAIA/AQAB
                                                    AAQAAAAABAAAAAABAAQAAAAAAQABAAQAAAAABAAAAAABAAEAAQAEAAAAAAEAAQAE/////wEAAQABAAQAAAAABAAAAAABAAEABP//
                                                    //8E/////wEAAQCjAg0CBAAAAADqASAMAAAAgAAAAIAAAACAGAAAAAAAAACAAAAAAAAAAIAAAAAAAAAAgAQAAACACAAAAAAAAACA
                                                    BAAAAIAEAAAAAAgAAAAAAAAAgAgAAAAAAAAAgAgAzMxMAQAAAAgAAAAAAAAAgAgAAAAAAAAAgAgAAAAAAAAAgAgAAAAAAAAAgAQA
                                                    AACABAAAAIAEAAAAgASc////BAAAAIAEAAAAgAgAAAAAAAAAgAQHAAAACAAAAAAAAACACAAAAAAAAACAEAwAAABob2dhbiByZXdp
                                                    c2gBAAQkAAAAAQABAAEACAAAAAAAAACABP////8BAAQAAAAAAQAEAAAAAAQAAAAAAQAEAAAAAAwIAAAAdGVzdC9jYXIBAAEABP//
                                                    //8BAA==
                                                    """;

    private const string LegacyFixtureBeforeDrowned = """
                                                      BwAMCAAAAHRlc3QvY2FyDgoAAAB0ZXN0L3N0YWdlxQQBwgQCAAAADQAAAAALAAAAAAAAABYAAAAAAAAAIQAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAsAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEgSAAAgAAAEAAAAA
                                                      AAAAAAAAAAABAAAAAAA3AAAAAAAAAL7///8NAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAASAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
                                                      AAAAAAAAAAAAAAAAAAYBBAAAAAAFAREAAACZAjkBEQ0AAABkZWZhdWx0X3N0YWdlAgMABAAAAAAEAAAAAAgAAAAAAADwPwgAAAAA
                                                      AADwPxAMAAAAaG9nYW4gcmV3aXNoBAoAAAAEAAAAAAQAAAAABAAAAAAEAAAAAAEAAQABAAEAAQEBAAEAAQAEAAAAAAQAAAAABAAA
                                                      AAAEZAAAAAQAAAAABGQAAAAEAAAAAAEBAQEBAC0KBAAAgD8EAACAPwQAAIA/BAAAgD8EAAAAAAQAAJZDBAAAgD8EAACAPwEAAQAE
                                                      AAAAAAQAAAAAAQAEAAAAAAEAAQAEAAAAAAQAAAAAAQABAAEABAAAAAABAAEABP////8BAAEAAQAEAAAAAAQAAAAAAQABAAT/////
                                                      BP////8BAAEAowINAgQAAAAA6gEgDAAAAIAAAACAAAAAgBgAAAAAAAAAgAAAAAAAAACAAAAAAAAAAIAEAAAAgAgAAAAAAAAAgAQA
                                                      AACABAAAAAAIAAAAAAAAAIAIAAAAAAAAAIAIAMzMTAEAAAAIAAAAAAAAAIAIAAAAAAAAAIAIAAAAAAAAAIAIAAAAAAAAAIAEAAAA
                                                      gAQAAACABAAAAIAEnP///wQAAACABAAAAIAIAAAAAAAAAIAEBwAAAAgAAAAAAAAAgAgAAAAAAAAAgBAMAAAAaG9nYW4gcmV3aXNo
                                                      AQAEJAAAAAEAAQABAAgAAAAAAAAAgAT/////AQAEAAAAAAEABAAAAAAEAAAAAAEABAAAAAAMCAAAAHRlc3QvY2FyAQABAAT/////
                                                      AQA=
                                                      """;

    private static Rad3d TestCar()
        => new([], CarStats.Default, new Rad3dWheelDef[4], null, [], [], false, [], "test/car");

    private static SavedTimeTrial Recording(int ticks)
    {
        var recording = new SavedTimeTrial(
            "test/car",
            "test/stage",
            new StageLoader(),
            new Rad3d([], castsShadow: false, fileName: "test/car")
        );
        for (var i = 0; i < ticks; i++)
            recording.DemoData.Ticks.Add(default);

        return recording;
    }
}
