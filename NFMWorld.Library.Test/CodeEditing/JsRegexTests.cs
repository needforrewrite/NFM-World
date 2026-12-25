using System.Text.RegularExpressions;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class JsRegexTests
{
    private static string? Match(string js, string text)
    {
        var regex = new Regex(JsRegex.Translate(js, false), RegexOptions.CultureInvariant);
        var match = regex.Match(text);

        return match.Success ? match.Value : null;
    }

    [TestMethod]
    [DataRow(@"\w+", "éab1_c", "ab1_c")]
    [DataRow(@"\d+", "٣12", "12")]
    [DataRow(@"[\w.]+", "é.a.b", ".a.b")]
    [DataRow(@"[^\W]+", "é ab", "ab")]
    [DataRow(@"\s", "a\uFEFFb", "\uFEFF")]
    [DataRow(@"\s", "a\u0085b", null)]
    [DataRow(".+", "ab\rc", "ab")]
    public void JavaScriptClassesAreAscii(string js, string text, string? expected) =>
        Assert.AreEqual(expected, Match(js, text));

    [TestMethod]
    [DataRow("{", "a{b", "{")]
    [DataRow("a{2}", "aaa", "aa")]
    [DataRow("a{,2}", "a{,2}", "a{,2}")]
    [DataRow("}", "}", "}")]
    [DataRow(@"[[\]]+", "x[]y", "[]")]
    [DataRow("[a&&b]+", "&&", "&&")]
    [DataRow("[+--]+", "+,-", "+,-")]
    [DataRow("[]", "abc", null)]
    [DataRow("[^]+", "a\nb", "a\nb")]
    public void BracesAndBracketsAreLiteralWhereJavaScriptSays(string js, string text, string? expected) =>
        Assert.AreEqual(expected, Match(js, text));

    [TestMethod]
    [DataRow("""\"\/\<\@\:""", "\"/<@:", "\"/<@:")]
    [DataRow(@"A\x42", "AB", "AB")]
    [DataRow("😀", "😀", "😀")]
    [DataRow(@"\u{1F600}", "😀", "😀")]
    [DataRow(@"\cJ", "\n", "\n")]
    [DataRow(@"\0", "\0", "\0")]
    [DataRow(@"[\b]", "\b", "\b")]
    [DataRow(@"(a)\1", "aa", "aa")]
    [DataRow(@"(?<x>a)\k<x>", "aa", "aa")]
    [DataRow("(?<=a)b", "ab", "b")]
    [DataRow(@"\p{Lu}+", "aBC", "BC")]
    [DataRow("a b#", "a b#", "a b#")]
    public void Escapes(string js, string text, string expected) => Assert.AreEqual(expected, Match(js, text));

    [TestMethod]
    [DataRow(@"[\w-.]+", "a-b.c é", "a-b.c")]
    [DataRow(@"[.-\d]+", "x-.1", "-.1")]
    [DataRow(@"[\W-z]+", "a z-!", " z-!")]
    [DataRow("[a-z]+", "-ab", "ab")]
    public void HyphensNextToClassEscapesAreLiteral(string js, string text, string expected) =>
        Assert.AreEqual(expected, Match(js, text));

    [TestMethod]
    public void DotAll()
    {
        Assert.IsTrue(Regex.IsMatch("a\rb", JsRegex.Translate("a.b", false, dotAll: true)));
        Assert.IsNull(Match("a.b", "a\rb"));
    }

    [TestMethod]
    public void IgnoreCase() =>
        Assert.IsTrue(Regex.IsMatch("SeLeCt", JsRegex.Translate("select", true), RegexOptions.CultureInvariant));
}
