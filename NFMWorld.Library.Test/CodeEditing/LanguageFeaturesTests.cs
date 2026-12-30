using System.Numerics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

/// <summary>Ported from gpui-monaco's <c>tests/language_features.rs</c> and <c>tests/providers.rs</c>.</summary>
[TestClass]
[DoNotParallelize]
public class LanguageFeaturesTests
{
    private EditorHost? _host;
    private readonly List<IDisposable> _registrations = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var registration in _registrations)
            registration.Dispose();
        _registrations.Clear();
        _host?.Cleanup();
        _host = null;
        FocusManager.ClearFocus();
    }

    private IDisposable Register(string? language, object provider)
    {
        var registration = LanguageFeatures.Register(language, provider);
        _registrations.Add(registration);

        return registration;
    }

    private EditorHost Make(string text, string? language = null, string? uri = null)
    {
        _host = new EditorHost(text, language, uri: uri);

        return _host;
    }

    private static Vector2 PointAt(EditorHost host, int row, int column)
    {
        var layout = host.Editor.LayoutForTests!;
        var line = layout.Lines.First(l => l.Row == row && l.ColumnStart <= column && column <= l.ColumnEnd);

        return new Vector2(
            layout.TextOriginX + line.XForColumn(column) + 1f,
            layout.LineTop(line.ViewLine) + 2f
        );
    }

    private static void MoveMouse(EditorHost host, Vector2 position, bool ctrl = false)
    {
        FocusManager.DispatchMouseMove(
            host.Root,
            new BaseMouseMoveEvent(position, MouseButtons.None, ctrl, false, false)
        );
    }

    private static void Click(EditorHost host, Vector2 position, bool ctrl = false)
    {
        var buttons = MouseButtons.Primary;
        host.Root.DispatchMousePressed(
            new BaseMouseEvent(position, MouseButton.Primary, buttons, ctrl, false, false)
        );
        host.Root.DispatchMouseReleased(
            new BaseMouseEvent(position, MouseButton.Primary, MouseButtons.None, ctrl, false, false)
        );
    }

    private sealed class StaticHover : IHoverProvider
    {
        public Hover? ProvideHover(ProviderContext context, TextPosition position)
        {
            var word = context.Rope.Line(position.Row).Trim();

            return new Hover([new MarkdownString($"**{word}**")]);
        }
    }

    [TestMethod]
    public void HoverShowsProviderAndMarkerContents()
    {
        Register("demo", new StaticHover());
        var host = Make("alpha beta\ngamma", "demo", "file:///main.demo");
        host.Editor.Model.SetMarkers(
            "lint",
            [
                new Marker
                {
                    Severity = MarkerSeverity.Error,
                    Message = "bad beta",
                    Range = new TextRange(new TextPosition(0, 6), new TextPosition(0, 10)),
                    Source = "demo",
            },
            ]
        );

        var position = PointAt(host, 0, 7);
        MoveMouse(host, position);
        Assert.IsFalse(host.Editor.IsHoverVisible);
        host.Pump(100f);
        Assert.IsFalse(host.Editor.IsHoverVisible);
        host.Pump(200f);
        Assert.IsTrue(host.Editor.IsHoverVisible);

        host.Type("x");
        Assert.IsFalse(host.Editor.IsHoverVisible);
    }

    [TestMethod]
    public void MarkersFollowEditsAndF8Navigates()
    {
        var host = Make("one\ntwo\nthree");
        var marker = (int row, MarkerSeverity severity) => new Marker
        {
            Severity = severity,
            Message = "problem",
            Range = new TextRange(new TextPosition(row, 0), new TextPosition(row, 3)),
        };
        host.Editor.Model.SetMarkers(
            "lint",
            [
                marker(1, MarkerSeverity.Warning),
                marker(2, MarkerSeverity.Error),
            ]
        );

        host.Stroke("enter");
        var rows = host.Editor.Model.Markers().Select(m => m.Range.Start.Row).ToList();
        CollectionAssert.AreEqual(new[] { 2, 3 }, rows);

        host.Stroke("f8");
        Assert.AreEqual(new TextPosition(2, 0), host.Editor.Selections[0].Head);
        host.Stroke("f8");
        Assert.AreEqual(new TextPosition(3, 0), host.Editor.Selections[0].Head);
        host.Stroke("shift-f8");
        Assert.AreEqual(new TextPosition(2, 0), host.Editor.Selections[0].Head);

        host.Editor.Model.SetMarkers("lint", []);
        Assert.IsEmpty(host.Editor.Model.Markers());
    }

    private sealed class Definitions : IDefinitionProvider
    {
        public IReadOnlyList<Location> ProvideDefinition(ProviderContext context, TextPosition position)
        {
            return position.Row == 1
                ? [new Location(null, new TextRange(new TextPosition(0, 3), new TextPosition(0, 7)))]
                : [new Location("file:///other.demo", new TextRange(new TextPosition(9, 0), new TextPosition(9, 1)))];
        }
    }

    [TestMethod]
    public void GoToDefinitionSameModelAndOtherModel()
    {
        Register(null, new Definitions());
        var host = Make("fn main() {}\nmain();", "demo", "file:///main.demo");
        var events = new List<Location>();
        host.Editor.OpenLocation = location => events.Add(location);

        // Ctrl+hover then Ctrl+click on `main` in row 1.
        var position = PointAt(host, 1, 1);
        MoveMouse(host, position, ctrl: true);
        host.Pump(60f);
        Click(host, position, ctrl: true);
        Assert.AreEqual(new TextPosition(0, 3), host.Editor.Selections[0].Head);

        // F12 on row 0 leads to another model: the host gets the location.
        host.Stroke("f12");
        Assert.IsTrue(events.Any(e => e.Uri == "file:///other.demo"));
    }

    private sealed class Signatures : ISignatureHelpProvider
    {
        public SignatureHelp? ProvideSignatureHelp(
            ProviderContext context,
            TextPosition position,
            SignatureHelpTrigger trigger
        )
        {
            var line = context.Rope.Line(position.Row);
            var before = line[..Math.Clamp(position.Column, 0, line.Length)];
            var open = before.LastIndexOf('(');

            if (open < 0)
                return null;
            var close = before.LastIndexOf(')');

            if (close > open)
                return null;
            var active = before[(open + 1)..].Count(ch => ch == ',');
            var parameters = new List<ParameterInformation>
            {
                new("a: i32"),
                new("b: i32"),
            };

            return new SignatureHelp(
                [new SignatureInformation("add(a: i32, b: i32)", parameters)],
                0,
                active
            );
        }
    }

    [TestMethod]
    public void SignatureHelpOpensOnTriggerAndCloses()
    {
        Register(null, new Signatures());
        var host = Make("", "demo");

        host.Type("add(");
        Assert.IsTrue(host.Editor.IsSignatureHelpVisible);
        host.Type("1, 2)");
        Assert.IsFalse(host.Editor.IsSignatureHelpVisible, "closes once the provider returns nothing");
        host.Type("; add(");
        Assert.IsTrue(host.Editor.IsSignatureHelpVisible);
        host.Stroke("escape");
        Assert.IsFalse(host.Editor.IsSignatureHelpVisible);
    }

    private sealed class Completions : ICompletionProvider
    {
        public IReadOnlyList<char> TriggerCharacters => ['.'];

        public CompletionList ProvideCompletions(
            ProviderContext context,
            TextPosition position,
            CompletionTrigger trigger
        )
        {
            var items = trigger.Kind == CompletionTriggerKind.TriggerCharacter && trigger.Character == '.'
                ? new List<CompletionItem>
                {
                    new("length", CompletionItemKind.Property) { CommitCharacters = ['('] },
                    new("push", CompletionItemKind.Method),
                }
                : new[] { "print", "println", "process", "private" }.Select(label => new CompletionItem(
                        label,
                        CompletionItemKind.Function
                    )
                )
                    .ToList();

            return new CompletionList { Items = items };
        }
    }

    private static List<string>? SuggestLabels(EditorHost host) => host.Editor.SuggestLabelsForTests();

    [TestMethod]
    public void CompletionFiltersNavigatesAndAccepts()
    {
        Register(null, new Completions());
        var host = Make("", "demo");
        host.Type("pr");
        CollectionAssert.AreEqual(
            new[] { "print", "println", "private", "process" },
            SuggestLabels(host)
        );
        host.Type("in");
        CollectionAssert.AreEqual(
            new[] { "print", "println" },
            SuggestLabels(host)
        );

        host.Stroke("down enter");
        Assert.AreEqual("println", host.Text);
        Assert.IsFalse(host.Editor.IsSuggestVisible);

        // Trigger character, commit character.
        host.Type(".");
        CollectionAssert.AreEqual(
            new[] { "length", "push" },
            SuggestLabels(host)
        );
        host.Type("(");
        Assert.AreEqual("println.length(", host.Text);

        // Escape closes; Ctrl+Space reopens.
        host.Type(" pri");
        Assert.IsTrue(host.Editor.IsSuggestVisible);
        host.Stroke("escape");
        Assert.IsFalse(host.Editor.IsSuggestVisible);
        host.Stroke("ctrl-space");
        Assert.IsTrue(host.Editor.IsSuggestVisible);

        // Deleting before the word start closes it.
        host.Stroke("backspace backspace backspace backspace");
        Assert.IsFalse(host.Editor.IsSuggestVisible);
    }

    [TestMethod]
    public void EscapeClosesSuggestAndIsHandledOnce()
    {
        Register(null, new Completions());
        var host = Make("", "demo");
        host.Type("pr");
        Assert.IsTrue(host.Editor.IsSuggestVisible);
        host.Stroke("escape");
        Assert.IsFalse(host.Editor.IsSuggestVisible);
        Assert.IsTrue(host.Editor.ConsumeHandledKey(Key.Escape));
        host.Stroke("escape");
        Assert.IsFalse(host.Editor.ConsumeHandledKey(Key.Escape));
    }

    private sealed class Words(string[] words) : ICompletionProvider
    {
        public IReadOnlyList<char> TriggerCharacters => ['.'];

        public CompletionList ProvideCompletions(
            ProviderContext context,
            TextPosition position,
            CompletionTrigger trigger
        )
        {
            var line = context.Rope.Line(position.Row);

            return new CompletionList
            {
                Items = words
                    .Select(word => new CompletionItem($"{word}:{line.Length}", CompletionItemKind.Keyword))
                    .ToList(),
            };
        }
    }

    [TestMethod]
    public void ProvidersAreSelectedByLanguageAndUnregister()
    {
        var rust = Register("rust", new Words(["fn"]));
        var all = Register(null, new Words(["any"]));

        Assert.AreEqual(2, LanguageFeatures.Providers<ICompletionProvider>("rust").Count());
        Assert.AreEqual(1, LanguageFeatures.Providers<ICompletionProvider>("json").Count());
        Assert.AreEqual(1, LanguageFeatures.Providers<ICompletionProvider>(null).Count());

        var model = new TextModel("let x").WithLanguage("rust").WithUri("file:///a.rs");
        var context = model.ProviderContext();
        Assert.AreEqual("file:///a.rs", context.Uri);
        var provider = LanguageFeatures.Providers<ICompletionProvider>("rust").First();
        var list = provider.ProvideCompletions(context, new TextPosition(0, 5), CompletionTrigger.Invoke);
        Assert.AreEqual("fn:5", list.Items[0].Label);

        rust.Dispose();
        all.Dispose();
        Assert.IsEmpty(LanguageFeatures.Providers<ICompletionProvider>("rust"));
    }
}
