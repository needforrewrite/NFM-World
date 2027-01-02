using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

[TestClass]
public class DirectiveDiagnosticsTests
{
    private static IReadOnlyList<Marker> Stage(string text) =>
        DirectiveDiagnostics.Analyze(new Rope(text), DirectiveCatalog.Stage);

    private static IReadOnlyList<Marker> Rad(string text) =>
        DirectiveDiagnostics.Analyze(new Rope(text), DirectiveCatalog.Rad);

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "NFMWorld.Library", "data", "stages")))
                return dir.FullName;
        }

        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "NFMWorld.Library", "data", "stages")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }

    private static bool Skipped(string name) =>
        name is ".git" or "bin" or "obj" or "scratch" or "publish" or "node_modules" or "NFMWorld.Library.Test";

    private static void FindDataDirectories(string directory, string root, string kind, List<string> found)
    {
        if (Skipped(Path.GetFileName(directory)))
            return;
        var relative = Path.GetRelativePath(root, directory);

        if (relative.EndsWith(Path.Combine("data", kind), StringComparison.OrdinalIgnoreCase))
        {
            found.Add(directory);

            return;
        }

        string[] children;

        try
        {
            children = Directory.GetDirectories(directory);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (var child in children)
            FindDataDirectories(child, root, kind, found);
    }

    private static List<string> DataFiles(string root, string kind, string extension)
    {
        var directories = new List<string>();
        FindDataDirectories(root, root, kind, directories);
        var files = new List<string>();
        foreach (var directory in directories)
            files.AddRange(Directory.EnumerateFiles(directory, extension, SearchOption.AllDirectories));
        files.Sort(StringComparer.Ordinal);

        return files;
    }

    [TestMethod]
    public void ShippedStageAndRadFilesHaveNoErrors()
    {
        var root = FindRepoRoot();
        var stageFiles = DataFiles(root, "stages", "*.txt");
        var radFiles = DataFiles(root, "models", "*.rad");
        Assert.IsTrue(stageFiles.Count >= 33, $"found only {stageFiles.Count} stage files");
        Assert.IsTrue(radFiles.Count >= 85, $"found only {radFiles.Count} rad files");

        foreach (var file in stageFiles)
        {
            var errors = Stage(File.ReadAllText(file)).Where(marker => marker.Severity == MarkerSeverity.Error).ToList();
            Assert.AreEqual(
                0,
                errors.Count,
                $"{Path.GetRelativePath(root, file)}: "
                + string.Join("; ", errors.Select(error => $"line {error.Range.Start.Row + 1}: {error.Message}"))
            );
        }

        foreach (var file in radFiles)
        {
            var errors = Rad(File.ReadAllText(file)).Where(marker => marker.Severity == MarkerSeverity.Error).ToList();
            Assert.AreEqual(
                0,
                errors.Count,
                $"{Path.GetRelativePath(root, file)}: "
                + string.Join("; ", errors.Select(error => $"line {error.Range.Start.Row + 1}: {error.Message}"))
            );
        }
    }

    [TestMethod]
    public void StageValidationMatchesTheLoader()
    {
        var tooFew = Stage("set(48,0,0)");
        Assert.AreEqual(1, tooFew.Count);
        Assert.AreEqual(MarkerSeverity.Error, tooFew[0].Severity);
        Assert.AreEqual(0, tooFew[0].Range.Start.Row);

        var badInt = Stage("nlaps(3.5)");
        Assert.AreEqual(1, badInt.Count);
        Assert.AreEqual(MarkerSeverity.Error, badInt[0].Severity);
        Assert.AreEqual(0, badInt[0].Range.Start.Row);

        var unknown = Stage("foo(1)");
        Assert.AreEqual(1, unknown.Count);
        Assert.AreEqual(MarkerSeverity.Warning, unknown[0].Severity);
        Assert.AreEqual(0, unknown[0].Range.Start.Row);

        Assert.AreEqual(0, Stage("set(48,0,0,0)p").Count);
        Assert.AreEqual(0, Stage("ds:?set(48,0,0,0)p // comment").Count);
        Assert.AreEqual(0, Stage("set(48,0,0,0,250,-10,5,1.5)").Count);
        Assert.AreEqual(0, Stage("polys(false)").Count);
        Assert.AreEqual(1, Stage("polys(1,2)").Count);
        Assert.AreEqual(0, Stage("rain(true)").Count);
        Assert.AreEqual(0, Stage("snow()").Count);
        Assert.AreEqual(0, Stage("clouds(255,255,255,5,-1500)").Count);
        Assert.AreEqual(0, Stage("clouds(123)").Count);
        Assert.AreEqual(1, Stage("clouds(1,2)").Count);
        Assert.AreEqual(0, Stage("chk(40,0,69200,0)").Count);
        Assert.AreEqual(0, Stage("chk(40,0,69200,0,250,1400,900,120,0,-350,0)").Count);
        Assert.AreEqual(1, Stage("chk(40,0,69200,0,250,1400,900,120,0,-350,oops)").Count);
        Assert.AreEqual(1, Stage("fset(48,0,0)").Count);
        Assert.AreEqual(0, Stage("fset(48,0,0,250,90)").Count);
        Assert.AreEqual(0, Stage("fix(41,-5400,48800,-1350,0)s").Count);
        Assert.AreEqual(1, Stage("fix(41,-5400,48800,-1350)").Count);
        Assert.AreEqual(0, Stage("terrain(1,2,3,-5,6)").Count);
        Assert.AreEqual(1, Stage("terrain(1,2)").Count);
        Assert.AreEqual(1, Stage("xstart(3)").Count);
        Assert.AreEqual(0, Stage("xstart(3,10,20,30)").Count);
        Assert.AreEqual(0, Stage("name(Sands, of Time)").Count);
        Assert.AreEqual(0, Stage("deathzone(0,0,0,100,200,10,5,1)").Count);
        Assert.AreEqual(1, Stage("deathzone(0,0,0,100,200,10,5)").Count);
    }

    [TestMethod]
    public void RadValidationMatchesTheParser()
    {
        Assert.AreEqual(0, Rad("grip(25.0)").Count);
        Assert.AreEqual(1, Rad("grip(nope)").Count);
        Assert.AreEqual(0, Rad("name(Radical One)").Count);
        Assert.AreEqual(0, Rad("c(g)").Count);
        Assert.AreEqual(0, Rad("c(255,0,0)").Count);
        Assert.AreEqual(1, Rad("c(255,0)").Count);
        Assert.AreEqual(0, Rad("decal").Count);
        Assert.AreEqual(0, Rad("decal(8.2)").Count);
        Assert.AreEqual(0, Rad("shiny").Count);
        Assert.AreEqual(0, Rad("shiny(2,1)").Count);
        Assert.AreEqual(0, Rad("blink(0.25,0.25)").Count);
        Assert.AreEqual(0, Rad("blink(0.25,0.25,0.5)").Count);
        Assert.AreEqual(0, Rad("blink(0.08,0.08,0.08,0.4)").Count);
        Assert.AreEqual(0, Rad("blink(0.08,0.08,0.08,0.4,0.2)").Count);
        Assert.AreEqual(0, Rad("blink").Count);
        Assert.AreEqual(1, Rad("blink()").Count);
        Assert.AreEqual(1, Rad("blink(0.25)").Count);
        Assert.AreEqual(1, Rad("blink(0,0.25)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,0)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,0.25,-1)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,0.25,0,1)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,0.25,0.1,0)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,0.25,0.1,0.1,-1)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,0.25,0.1,0.1,0.1,0.1)").Count);
        Assert.AreEqual(1, Rad("blink(0.25,nope)").Count);
        Assert.AreEqual(0, Rad("wheel(2)").Count);
        Assert.AreEqual(0, Rad("w(-50,0,80,0,10,17)").Count);
        Assert.AreEqual(0, Rad("w(-50,0,80,0,10,17,-12.5)").Count);
        Assert.AreEqual(0, Rad("w(-50,0,80,0,10,17,-12.5,2.25)").Count);
        Assert.AreEqual(1, Rad("w(-50,0,80,0,10,17,bad,2.25)").Count);
        Assert.AreEqual(1, Rad("w(-50,0,80,0,10)").Count);
        Assert.AreEqual(0, Rad("rims(1,2,3,4,5)").Count);
        Assert.AreEqual(0, Rad("atline(x,0)").Count);
        Assert.AreEqual(1, Rad("atline(x)").Count);
        Assert.AreEqual(0, Rad("road(1)").Count);
        Assert.AreEqual(0, Rad("fs(0)").Count);

        Assert.AreEqual(0, Rad("<p>\np(0,0,0)\n</p>").Count);
        var unclosed = Rad("<p>\np(0,0,0)");
        Assert.AreEqual(1, unclosed.Count);
        Assert.AreEqual(MarkerSeverity.Error, unclosed[0].Severity);
        Assert.AreEqual(0, unclosed[0].Range.Start.Row);
        var unexpected = Rad("</p>");
        Assert.AreEqual(1, unexpected.Count);
        Assert.AreEqual(MarkerSeverity.Warning, unexpected[0].Severity);
    }

    private static (int Start, string Type)[] Tokens(Language language, string line) =>
        [.. language.Tokenizer!.TryTokenize(line, language.Tokenizer.InitialState)
            .Tokens.Select(token => (token.Start, token.Type))];

    private static (int Start, string Type)[] TypedTokens(Language language, string line) =>
        [.. Tokens(language, line).Where(token => token.Type.Length > 0)];

    private static void AssertTypedTokens(Language language, string line, params (int Start, string Type)[] expected)
    {
        var actual = TypedTokens(language, line);
        Assert.AreEqual(
            expected.Length,
            actual.Length,
            $"{line}: {string.Join(", ", actual.Select(token => $"{token.Start}:{token.Type}"))}"
        );
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], actual[i], $"{line} token {i}");
    }

    [TestMethod]
    public void StageTokenTypes()
    {
        var language = StageLanguage.CreateLanguage();
        AssertTypedTokens(
            language,
            "set(48,0,0,0)p",
            (0, "keyword"),
            (4, "type"),
            (7, "number"),
            (9, "number"),
            (11, "number"),
            (13, "annotation")
        );
        AssertTypedTokens(
            language,
            "name(Ghosts and Magic)",
            (0, "keyword"),
            (5, "string")
        );
        AssertTypedTokens(language, "foo(1)", (0, "identifier"), (4, "number"));
        AssertTypedTokens(language, "// comment", (0, "comment"));
        AssertTypedTokens(
            language,
            "ds:?fog(1,2,3)",
            (0, "annotation"),
            (4, "keyword"),
            (8, "number"),
            (10, "number"),
            (12, "number")
        );
        AssertTypedTokens(
            language,
            "soundtrack(nfm2,stage10.radq)",
            (0, "keyword"),
            (11, "type"),
            (16, "string")
        );
        AssertTypedTokens(
            language,
            "set(48,0,0,0)p // comment",
            (0, "keyword"),
            (4, "type"),
            (7, "number"),
            (9, "number"),
            (11, "number"),
            (13, "annotation"),
            (15, "comment")
        );
    }

    [TestMethod]
    public void RadTokenTypes()
    {
        var language = RadLanguage.CreateLanguage();
        AssertTypedTokens(language, "grip(25.0)", (0, "keyword"), (5, "number"));
        AssertTypedTokens(language, "name(Radical One)", (0, "keyword"), (5, "string"));
        AssertTypedTokens(language, "<p>", (0, "tag"));
        AssertTypedTokens(language, "</p> // comment", (0, "tag"), (5, "comment"));
        AssertTypedTokens(language, "MaxRadius(300)", (0, "identifier"), (10, "number"));
        AssertTypedTokens(language, "road()", (0, "keyword"));
        AssertTypedTokens(language, "glass", (0, "keyword"));
        var wheel = TypedTokens(language, "w(-50,0,80,0,10,17)");
        Assert.AreEqual("keyword", wheel[0].Type);
        Assert.AreEqual(0, wheel[0].Start);
        Assert.AreEqual(2, wheel[1].Start);
        Assert.AreEqual(6, wheel.Count(token => token.Type == "number"));
    }

    [TestMethod]
    public void ProvidersCompleteHoverAndSign()
    {
        var stage = StageLanguage.CreateLanguage();
        GameCodeLanguages.Register(() => ["masheen", "48"]);
        GameCodeLanguages.Register(() => ["masheen", "48"]);

        Assert.AreEqual(1, LanguageFeatures.Providers<ICompletionProvider>(stage.Id).Count());
        Assert.AreEqual(1, LanguageFeatures.Providers<IHoverProvider>(stage.Id).Count());
        Assert.AreEqual(1, LanguageFeatures.Providers<ISignatureHelpProvider>(stage.Id).Count());
        Assert.IsNotNull(LanguageRegistry.ForId(StageLanguage.Id));
        Assert.IsNotNull(LanguageRegistry.ForId(RadLanguage.Id));

        var completion = LanguageFeatures.Providers<ICompletionProvider>(stage.Id).Single();
        var context = new ProviderContext(null, stage.Id, new Rope("se"));
        var suggest = completion.ProvideCompletions(
            context,
            new TextPosition(0, 2),
            new CompletionTrigger(CompletionTriggerKind.Invoke)
        );
        var set = suggest.Items.Single(item => item.Label == "set");
        Assert.AreEqual("set(", set.InsertText);
        Assert.AreEqual(new TextRange(new TextPosition(0, 0), new TextPosition(0, 2)), set.Range);

        var noArgs = completion.ProvideCompletions(
            new ProviderContext(null, stage.Id, new Rope("light")),
            new TextPosition(0, 5),
            new CompletionTrigger(CompletionTriggerKind.Invoke)
        );
        Assert.AreEqual("lightson", noArgs.Items.Single(item => item.Label == "lightson").InsertText);
        Assert.AreEqual("lightdir(", noArgs.Items.Single(item => item.Label == "lightdir").InsertText);

        var parts = completion.ProvideCompletions(
            new ProviderContext(null, stage.Id, new Rope("set(ma")),
            new TextPosition(0, 6),
            new CompletionTrigger(CompletionTriggerKind.Invoke)
        );
        Assert.AreEqual("masheen", parts.Items.Single().InsertText);

        var hover = LanguageFeatures.Providers<IHoverProvider>(stage.Id).Single()
            .ProvideHover(new ProviderContext(null, stage.Id, new Rope("fog(1,2,3)")), new TextPosition(0, 1));
        Assert.IsNotNull(hover);
        StringAssert.Contains(hover.Contents[0].Text, "fog(red: int, green: int, blue: int)");
        StringAssert.Contains(hover.Contents[0].Text, "fog colour");

        var signatureProvider = LanguageFeatures.Providers<ISignatureHelpProvider>(stage.Id).Single();
        Assert.IsTrue(signatureProvider.TriggerCharacters.Contains('('));
        Assert.IsTrue(signatureProvider.TriggerCharacters.Contains(','));
        var signature = signatureProvider.ProvideSignatureHelp(
            new ProviderContext(null, stage.Id, new Rope("set(48,")),
            new TextPosition(0, 7),
            new SignatureHelpTrigger(SignatureHelpTriggerKind.TriggerCharacter, ',')
        );
        Assert.IsNotNull(signature);
        Assert.AreEqual(1, signature.ActiveParameter);
        StringAssert.StartsWith(signature.Signatures[0].Label, "set(part: text, x: int, z: int, angle: int");
    }

    [TestMethod]
    public void ThemeColorsAndTokens()
    {
        var theme = CodeEditorTheme.Nfmw;
        Assert.AreEqual("nfmw", theme.Name);
        Assert.AreEqual(EditorColors.ParseHexColor("#060C18"), theme.Colors.Background);
        Assert.AreEqual(EditorColors.ParseHexColor("#DCE8FF"), theme.Colors.Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#24477F"), theme.Colors.SelectionBackground);
        Assert.AreEqual(EditorColors.ParseHexColor("#80AAFF"), theme.StyleFor("keyword").Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#B5E3A8"), theme.StyleFor("number").Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#FFC98A"), theme.StyleFor("string").Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#5FD8C8"), theme.StyleFor("type").Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#6F83A6"), theme.StyleFor("comment").Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#D79BFF"), theme.StyleFor("tag").Foreground);
        Assert.AreEqual(EditorColors.ParseHexColor("#FF9EA8"), theme.StyleFor("annotation").Foreground);
    }
}
