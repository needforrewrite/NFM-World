using Maxine.Extensions.Mathematics;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class ThemeTests
{
    [TestMethod]
    public void HexColors()
    {
        Assert.AreEqual<Color?>(new Color(255, 255, 255, 255), EditorColors.ParseHexColor("#fff"));
        Assert.AreEqual<Color?>(new Color(0x11, 0x22, 0x33, 0x44), EditorColors.ParseHexColor("#11223344"));
        Assert.IsNull(EditorColors.ParseHexColor("nope"));
    }

    [TestMethod]
    public void MonacoRulesResolveTokenNames()
    {
        var theme = EditorTheme.VsDark();
        var keyword = theme.StyleFor("keyword");
        Assert.AreEqual(EditorColors.ParseHexColor("#569CD6"), keyword.Foreground);
        var key = theme.StyleFor("string.key.json");
        Assert.AreEqual(EditorColors.ParseHexColor("#9CDCFE"), key.Foreground);
        var function = theme.StyleFor("function");
        Assert.AreEqual<Color?>(null, function.Foreground, "Monaco's vs-dark doesn't color functions");
    }

    [TestMethod]
    public void VsCodeThemeJson()
    {
        const string json = """
                            {
                                // Dark+ excerpt
                                "name": "Test Dark+",
                                "type": "dark",
                                "colors": { "editor.background": "#1E1E1E", "editorLineNumber.activeForeground": "#C6C6C6" },
                                "tokenColors": [
                                    { "scope": "keyword", "settings": { "foreground": "#569CD6" } },
                                    { "scope": ["keyword.control", "keyword.control.flow"], "settings": { "foreground": "#C586C0" } },
                                    { "scope": "entity.name.function, support.function", "settings": { "foreground": "#DCDCAA" } },
                                    { "scope": "comment", "settings": { "foreground": "#6A9955", "fontStyle": "italic" } }
                                ]
                            }
                            """;
        var theme = EditorTheme.FromVsCodeJson(json);
        Assert.AreEqual("Test Dark+", theme.Name);
        var function = theme.StyleFor("function.method");
        Assert.AreEqual(EditorColors.ParseHexColor("#DCDCAA"), function.Foreground);
        var flow = theme.StyleFor("keyword.return");
        Assert.AreEqual(EditorColors.ParseHexColor("#C586C0"), flow.Foreground);
        var comment = theme.StyleFor("comment");
        Assert.IsTrue(comment.Italic);
    }
}
