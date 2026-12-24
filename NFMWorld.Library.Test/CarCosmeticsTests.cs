using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary;
using NFMWorldLibrary.Files;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class CarCosmeticsTests
{
    [TestMethod]
    public void Normalize_HostileValues_AreBounded()
    {
        var result = CarCosmetics.Normalize(new CarCosmetics
        {
            Trail = (TrailStyle)200,
            Wasted = (WastedStyle)200,
            WheelAsset = "../../secret",
            Finishes =
            [
                new CarFinish { Pattern = FinishPattern.Stars, PatternScale = float.NaN },
                new CarFinish { Shape = (FinishShape)99 },
                null, null, new CarFinish { Pattern = FinishPattern.Dots }
            ]
        });

        Assert.AreEqual(TrailStyle.None, result.Trail);
        Assert.AreEqual(WastedStyle.Fire, result.Wasted);
        Assert.IsNull(result.WheelAsset);
        Assert.AreEqual(CarPaint.SlotCount, result.Finishes!.Length);
        Assert.AreEqual(1f, result.Finishes[0]!.PatternScale);
        Assert.IsNull(result.Finishes[1]);
    }

    [TestMethod]
    public void Replay_KeepsCosmetics_AndLoadsWithout()
    {
        var bare = new SavedTimeTrial("nfmm/radicalone", "stage", null!, null!);
        Assert.IsNull(SavedTimeTrial.Load(bare.ToBytes())!.Cosmetics);

        bare.Cosmetics = new CarCosmetics { Trail = TrailStyle.Bubbles, Wasted = WastedStyle.Frozen };
        var loaded = SavedTimeTrial.Load(bare.ToBytes())!;

        Assert.AreEqual("nfmm/radicalone", loaded.CarName);
        Assert.AreEqual(TrailStyle.Bubbles, loaded.Cosmetics!.Trail);
        Assert.AreEqual(WastedStyle.Frozen, loaded.Cosmetics.Wasted);

        bare.Cosmetics = new CarCosmetics { SpeedColors = true };
        var old = SavedTimeTrial.Load(bare.ToBytes())!.Cosmetics!;
        Assert.IsFalse(old.SpeedColors);
        Assert.HasCount(CarPaint.SlotCount, old.Finishes!);
        Assert.IsTrue(old.Finishes!.All(finish => finish!.Coat == PaintCoat.Speed));
    }

    [TestMethod]
    public void Restrict_SpeedPaint_NeedsItsOwnItem()
    {
        PaintCoat Worn(params string[] owned) => CosmeticEntitlements.Restrict(
            new CarCosmetics { Finishes = [new CarFinish { Coat = PaintCoat.Speed }] },
            "nfmm/radicalone",
            [.. owned.Select(value => new CosmeticItem(1, "c", CosmeticKind.Coat, value, [], false, ItemRarity.Rare))]
        ).Finishes![0]!.Coat;

        Assert.AreEqual(PaintCoat.Standard, Worn());
        Assert.AreEqual(PaintCoat.Standard, Worn("Flake"));
        Assert.AreEqual(PaintCoat.Speed, Worn("Speed"));
    }

    [TestMethod]
    public void Restrict_ThreeStopStart_ComesFromTheItemUnlessDyeable()
    {
        var requested = new CarCosmetics
        {
            Finishes =
            [
                new CarFinish
                {
                    Shape = FinishShape.Radial, Middle = new(0, 255, 0), End = new(0, 0, 255), Start = new(9, 9, 9)
                }
            ]
        };
        Color3? Worn(bool dyeable, params int[] colors) => CosmeticEntitlements.Restrict(
            requested,
            "nfmm/radicalone",
            [new CosmeticItem(1, "g", CosmeticKind.ThreeStopGradient, "", colors, dyeable, ItemRarity.Rare)]
        ).Finishes![0]!.Start;

        Assert.AreEqual(new Color3(255, 0, 0), Worn(false, 0x00FF00, 0x0000FF, 0xFF0000));
        Assert.IsNull(Worn(false, 0x00FF00, 0x0000FF));
        Assert.AreEqual(new Color3(9, 9, 9), Worn(true, 0x00FF00, 0x0000FF));
    }
}
