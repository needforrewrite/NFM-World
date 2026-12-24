using NFMWorld.Gameplay;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class CosmeticPreviewTests
{
    [TestMethod]
    public void Parse_ReadsKindColoursAndAValueWithSeparators()
    {
        var item = CosmeticPreview.Parse("Skin;;nfmm/formula7|Red; white");
        Assert.AreEqual(CosmeticKind.Skin, item!.Kind);
        Assert.AreEqual("nfmm/formula7|Red; white", item.Value);

        item = CosmeticPreview.Parse("ThreeStopGradient;FF7A18,6A35C2,010203;");
        CollectionAssert.AreEqual(new[] { 0xFF7A18, 0x6A35C2, 0x010203 }, item!.Colors);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("Pattern")]
    [DataRow("Nope;;Stars")]
    [DataRow("99;;Stars")]
    [DataRow("Pattern;12345;Stars")]
    [DataRow("Pattern;-12345;Stars")]
    [DataRow("Pattern;GGGGGG;Stars")]
    public void Parse_RefusesAnythingElse(string? text) => Assert.IsNull(CosmeticPreview.Parse(text));

    [TestMethod]
    public void Wear_CoversEveryPaintSlot_InTheStoredColourOrder()
    {
        var worn = CosmeticPreview.Wear(CosmeticPreview.Parse("ThreeStopGradient;FF7A18,6A35C2,010203;")!);

        Assert.HasCount(CarPaint.SlotCount, worn.Finishes!);

        foreach (var finish in worn.Finishes!)
        {
            Assert.AreEqual(new Color3(255, 122, 24), finish!.Middle);
            Assert.AreEqual(new Color3(106, 53, 194), finish.End);
            Assert.AreEqual(new Color3(1, 2, 3), finish.Start);
            Assert.AreNotEqual(FinishShape.Solid, finish.Shape);
        }
    }

    [TestMethod]
    public void Wear_ShowsSomethingForEveryKindButSkins()
    {
        var plain = System.Text.Json.JsonSerializer.Serialize(new CarCosmetics());

        foreach (var (kind, value) in new[]
        {
            (CosmeticKind.Pattern, "Stars"), (CosmeticKind.Coat, "Flake"), (CosmeticKind.Coat, "Speed"), (CosmeticKind
                .ThreeStopGradient, ""),
            (CosmeticKind.OutlineColor, ""), (CosmeticKind.OutlineGradient, ""), (CosmeticKind.Stonecold, ""),
            (CosmeticKind.Trail, "Stars"), (CosmeticKind.SkidMarks, ""), (CosmeticKind.DustColor, ""),
            (CosmeticKind.Wasted, "Ascend"), (CosmeticKind.Wheel, "archive/" + new string('a', 64))
        })
        {
            var worn = CosmeticPreview.Wear(new CosmeticItem(0, "", kind, value, [0x112233, 0x445566], false, ItemRarity.Common));
            Assert.AreNotEqual(plain, System.Text.Json.JsonSerializer.Serialize(worn), kind.ToString());
        }
    }

    [TestMethod]
    public void Request_CarriesTheItem_OnlyInCosmeticMode()
    {
        const string item = "Pattern;B3122E;Checker";
        var request = ArchivePreviewRequest.Parse("cosmetic", "abc", null, null, item);

        Assert.AreEqual(ArchivePreviewMode.Cosmetic, request!.Mode);
        Assert.AreEqual("Checker", request.Item!.Value);
        Assert.IsNull(ArchivePreviewRequest.Parse("model", "abc", null, null, item)!.Item);
        // An unreadable item still shows the car.
        Assert.IsNull(ArchivePreviewRequest.Parse("cosmetic", "abc", null, null, "junk")!.Item);
    }
}
