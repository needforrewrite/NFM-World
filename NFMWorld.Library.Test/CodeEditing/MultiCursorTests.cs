using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.CodeEditing;

namespace NFMWorld.Library.Test.CodeEditing;

/// <summary>
/// Ported from gpui-monaco's <c>tests/multicursor.rs</c> (itself from Monaco's multicursor
/// tests). Selections are 1-based <c>(startLine, startColumn, endLine, endColumn)</c>.
/// </summary>
[TestClass]
[DoNotParallelize]
public class MultiCursorTests
{
    private EditorHost? _host;

    [TestCleanup]
    public void Cleanup()
    {
        _host?.Cleanup();
        _host = null;
        FocusManager.ClearFocus();
    }

    private EditorHost Setup(params string[] lines)
    {
        _host = new EditorHost(string.Join("\n", lines));

        return _host;
    }

    private static List<(int, int, int, int)> Get(EditorHost host) =>
        host.Editor.Selections
            .Select(selection =>
                {
                    var start = selection.Start;
                    var end = selection.End;

                    return (start.Row + 1, start.Column + 1, end.Row + 1, end.Column + 1);
                }
            )
            .ToList();

    private static void AddNext(EditorHost host) => host.Editor.AddSelectionToNextFindMatch();

    [TestMethod]
    public void Issue8817SelectHighlightsKeepsPrimary()
    {
        var host = Setup("var x = (3 * 5)", "var y = (3 * 5)", "var z = (3 * 5)");
        host.SetSelections((2, 9, 2, 16));
        host.Editor.SelectAllOccurrences();
        CollectionAssert.AreEqual(new[] { (2, 9, 2, 16), (1, 9, 1, 16), (3, 9, 3, 16) }, Get(host));
        host.Stroke("escape");
        CollectionAssert.AreEqual(new[] { (2, 9, 2, 16) }, Get(host));
    }

    [TestMethod]
    public void Issue5400SelectAllOccurrencesUsesFindRegex()
    {
        var host = Setup("something", "someething", "someeething", "nothing");
        host.Stroke("secondary-f");
        host.Editor.SetFindOptions(host.Editor.FindOptions with
        {
            Query = "some+thing",
            IsRegex = true,
        });
        host.SetSelections((2, 1, 2, 11));
        host.Editor.SelectAllOccurrences();
        CollectionAssert.AreEqual(
            new[] { (2, 1, 2, 11), (1, 1, 1, 10), (3, 1, 3, 12) },
            Get(host)
        );
    }

    [TestMethod]
    public void Issue6661TouchingRanges()
    {
        var host = Setup("abcabc", "abc", "abcabc");
        host.SetSelections((1, 1, 1, 4));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (1, 4, 1, 7) }, Get(host));
        AddNext(host);
        AddNext(host);
        AddNext(host);
        CollectionAssert.AreEqual(
            new[]
            {
                (1, 1, 1, 4),
                (1, 4, 1, 7),
                (2, 1, 2, 4),
                (3, 1, 3, 4),
                (3, 4, 3, 7),
            },
            Get(host)
        );
        host.Type("z");
        CollectionAssert.AreEqual(
            new[]
            {
                (1, 2, 1, 2),
                (1, 3, 1, 3),
                (2, 2, 2, 2),
                (3, 2, 3, 2),
                (3, 3, 3, 3),
            },
            Get(host)
        );
        Assert.AreEqual("zz\nz\nzz", host.Text);
    }

    [TestMethod]
    public void AddNextFromSingleCollapsedSelection()
    {
        var host = Setup("abc pizza", "abc house", "abc bar");
        host.SetSelections((1, 2, 1, 2));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4) }, Get(host));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4) }, Get(host));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4), (3, 1, 3, 4) }, Get(host));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4), (3, 1, 3, 4) }, Get(host));
    }

    [TestMethod]
    public void AddNextFromTwoSelectionsOneCollapsed()
    {
        foreach (var initial in new[]
                 {
                     new[] { (1, 1, 1, 4), (2, 2, 2, 2) },
                     new[] { (1, 2, 1, 2), (2, 1, 2, 4) },
                 })
        {
            var host = Setup("abc pizza", "abc house", "abc bar");
            host.SetSelections(initial);
            AddNext(host);
            CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4) }, Get(host));
            AddNext(host);
            CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4), (3, 1, 3, 4) }, Get(host));
            AddNext(host);
            CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4), (3, 1, 3, 4) }, Get(host));
            _host?.Cleanup();
            _host = null;
        }
    }

    [TestMethod]
    public void AddNextFromAllCollapsedSelections()
    {
        var host = Setup("abc pizza", "abc house", "abc bar");
        host.SetSelections((1, 2, 1, 2), (2, 2, 2, 2), (3, 1, 3, 1));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4), (3, 1, 3, 4) }, Get(host));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (2, 1, 2, 4), (3, 1, 3, 4) }, Get(host));
        host.SetSelections((1, 6, 1, 6), (2, 6, 2, 6), (3, 6, 3, 6));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 5, 1, 10), (2, 5, 2, 10), (3, 5, 3, 8) }, Get(host));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 5, 1, 10), (2, 5, 2, 10), (3, 5, 3, 8) }, Get(host));
    }

    [TestMethod]
    public void Issue20651CaseInsensitiveWithFindOptions()
    {
        var host = Setup("test", "testte", "Test", "testte", "test");
        host.Stroke("secondary-f");
        host.Editor.SetFindOptions(host.Editor.FindOptions with { Query = "test" });
        host.SetSelections((1, 1, 1, 5));
        AddNext(host);
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 5), (2, 1, 2, 5) }, Get(host));
        AddNext(host);
        CollectionAssert.AreEqual(
            new[] { (1, 1, 1, 5), (2, 1, 2, 5), (3, 1, 3, 5) },
            Get(host)
        );
    }

    [TestMethod]
    public void Keybindings()
    {
        var host = Setup("foo bar foo", "foo");
        host.Stroke("secondary-d secondary-d secondary-d");
        CollectionAssert.AreEqual(new[] { (1, 1, 1, 4), (1, 9, 1, 12), (2, 1, 2, 4) }, Get(host));
        host.Stroke("escape");
        host.Stroke("secondary-shift-l");
        Assert.AreEqual(3, Get(host).Count);
    }
}
