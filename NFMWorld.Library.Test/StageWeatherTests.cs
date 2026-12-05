using NFMWorld.UI;
using NFMWorldLibrary;
using TightPack;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageWeatherTests
{
    [TestMethod]
    [DataRow("", null, null)]
    [DataRow("rain()", "rain()", null)]
    [DataRow("rain(true)", "rain()", null)]
    [DataRow("rain(210,5,45)\nrain()", "rain()", null)]
    [DataRow("rain(0,0,0)", "rain(0,0,0)", null)]
    [DataRow("rain(-5,48,500)", "rain(0,48,255)", null)]
    [DataRow("snow()", null, "snow()")]
    [DataRow("rain(210,5,45)\nds:?snow(0,128,255)", "rain(210,5,45)", "snow(0,128,255)")]
    [DataRow("snow(0,0,0)", null, "snow(0,0,0)")]
    [DataRow("snow(-5,48,500)", null, "snow(0,48,255)")]
    [DataRow("rain(210,5,45)\nsnow()\nrain(false)\nsnow(false)", null, null)]
    public void WeatherSurvivesPackingAndCodeReconstruction(string directives, string? rain, string? snow)
    {
        var stage = StageLoader.FromLines("weather-test", directives.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.AreEqual(rain is not null, stage.RainEnabled);
        Assert.AreEqual(snow is not null, stage.SnowColor.HasValue);
        Assert.AreEqual(0, stage.unknownParameters.Count);

        var packed = TightPackSerializer.Deserialize<StageLoader>(TightPackSerializer.Serialize(in stage));
        Assert.IsNotNull(packed);
        Assert.AreEqual(stage.RainEnabled, packed.RainEnabled);
        Assert.AreEqual(stage.RainColor, packed.RainColor);
        Assert.AreEqual(stage.SnowColor, packed.SnowColor);

        var code = StageCode.Reconstruct(packed);
        var lines = code.Text.Split('\n', StringSplitOptions.TrimEntries);
        Assert.AreEqual(rain, lines.SingleOrDefault(line => line.StartsWith("rain(", StringComparison.Ordinal)));
        Assert.AreEqual(snow, lines.SingleOrDefault(line => line.StartsWith("snow(", StringComparison.Ordinal)));

        var reloaded = StageLoader.FromLines("weather-test", lines);
        Assert.AreEqual(stage.RainEnabled, reloaded.RainEnabled);
        Assert.AreEqual(stage.RainColor, reloaded.RainColor);
        Assert.AreEqual(stage.SnowColor, reloaded.SnowColor);
    }

    [TestMethod]
    public void EditorSourceMergeCanRecolorAndDisableWeather()
    {
        const string source = "// Stage notes\r\n?rain()\r\nds:snow()\r\n";
        const string baseline = "rain()\nsnow()\n";
        const string edited = "rain(255,60,30)\nsnow(140,90,255)\n";
        var saved = StageSourceMerge.Apply(source, baseline, edited);

        Assert.AreEqual("// Stage notes\r\nrain(255,60,30)\r\nsnow(140,90,255)\r\n", saved);
        Assert.AreEqual("// Stage notes\r\n", StageSourceMerge.Apply(saved, edited, ""));
    }
}
