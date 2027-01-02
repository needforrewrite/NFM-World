using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Util;

namespace NFMWorld.Library.Test;

[TestClass]
public class BlinkOutlineTests
{
    private static Rad3dPoly Poly(
        LineType? lineType = LineType.Flat,
        float on = 0f,
        float off = 0f,
        float phase = 0f,
        float on2 = 0f,
        float off2 = 0f
    ) => new()
    {
        Color = new Color3(200, 40, 90),
        PolyType = PolyType.Flat,
        LineType = lineType,
        BlinkOn = on,
        BlinkOff = off,
        BlinkPhase = phase,
        BlinkOn2 = on2,
        BlinkOff2 = off2
    };

    [TestMethod]
    public void Pack_ZeroesTheShaderPayloadForOrdinaryOutlines()
    {
        Assert.AreEqual(default, BlinkOutline.Pack(Poly()));
        Assert.AreEqual(0f, BlinkOutline.PackSecondOff(Poly()));

        // Blink is active only when BlinkOn > 0; leftover off/phase values must not leak into the shader.
        Assert.AreEqual(default, BlinkOutline.Pack(Poly(off: 0.25f, phase: 3f, on2: 0.1f, off2: 0.2f)));
        Assert.AreEqual(0f, BlinkOutline.PackSecondOff(Poly(off: 0.25f, phase: 3f, on2: 0.1f, off2: 0.2f)));
    }

    [TestMethod]
    public void Pack_CarriesBothPulsesForBlinkenlights()
    {
        var poly = Poly(on: 0.25f, off: 0.5f, phase: 0.125f, on2: 0.1f, off2: 0.2f);

        Assert.AreEqual(new Vector4(0.25f, 0.5f, 0.125f, 0.1f), BlinkOutline.Pack(poly));
        Assert.AreEqual(0.2f, BlinkOutline.PackSecondOff(poly));
    }

    [TestMethod]
    [DataRow(LineType.Flat)]
    [DataRow(LineType.Colored)]
    [DataRow(LineType.Charged)]
    [DataRow(LineType.BrightColored)]
    public void ResolveColor_BlinkenlightUsesItsOwnOpaqueColor(LineType lineType)
    {
        var color = BlinkOutline.ResolveColor(Poly(lineType, on: 0.25f, off: 0.25f), coloredAlpha: 0);

        Assert.AreEqual(new Color(200, 40, 90, 255), color);
    }

    [TestMethod]
    public void ResolveColor_OrdinaryOutlinesKeepTheirExistingColors()
    {
        Assert.AreEqual(Color.Black, BlinkOutline.ResolveColor(Poly(), coloredAlpha: 0));
        Assert.AreEqual(new Color(200, 40, 90, 255), BlinkOutline.ResolveColor(Poly(LineType.Charged), coloredAlpha: 0));
        Assert.AreEqual(new Color(200, 40, 90, 255), BlinkOutline.ResolveColor(Poly(LineType.BrightColored), coloredAlpha: 0));

        var colored = BlinkOutline.ResolveColor(Poly(LineType.Colored), coloredAlpha: 64);
        Assert.AreEqual(new Color(200, 40, 90, 64), colored);
    }
}
