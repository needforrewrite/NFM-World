using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI.Routes;

namespace NFMWorld.Library.Test;

[TestClass]
public class StageSelectSearchNavigationTests
{
    private readonly List<string> _selected = [];
    private readonly List<string> _searches = [];
    private StageSelectState _state = null!;

    private StageSelectView.Actions Actions => new(
        CollectionSelected: _ => { },
        StageSelected: id => _selected.Add(id),
        SearchChanged: query => _searches.Add(query),
        Confirm: () => { },
        Back: () => { }
    );

    [TestInitialize]
    public void Setup()
    {
        IBackend.Backend = new DummyBackend();
        FocusManager.ClearFocus();
        _selected.Clear();
        _searches.Clear();
        _state = new StageSelectState
        {
            Stages = { Value = [new StageOption("a", "A"), new StageOption("b", "B"), new StageOption("c", "C")] },
            Selected = { Value = "a" },
        };
    }

    [TestCleanup]
    public void Cleanup() => FocusManager.ClearFocus();

    [TestMethod]
    public void SearchFocused_Down_StillNavigatesTheList()
    {
        FocusManager.FocusedNode = new TextInput();

        Assert.IsTrue(StageSelectView.HandleKey(_state, Actions, Key.Down));
        CollectionAssert.AreEqual(new[] { "b" }, _selected);
    }

    [TestMethod]
    public void SearchFocused_Up_StillNavigatesTheList()
    {
        FocusManager.FocusedNode = new TextInput();

        Assert.IsTrue(StageSelectView.HandleKey(_state, Actions, Key.Up));
        CollectionAssert.AreEqual(new[] { "c" }, _selected);
    }

    [TestMethod]
    public void SearchFocused_Left_StaysWithTheField()
    {
        FocusManager.FocusedNode = new TextInput();

        Assert.IsFalse(StageSelectView.HandleKey(_state, Actions, Key.Left));
        Assert.AreEqual(0, _selected.Count);
    }

    [TestMethod]
    public void SearchFocused_Escape_ClearsSearchAndUnfocuses()
    {
        FocusManager.FocusedNode = new TextInput();

        Assert.IsTrue(StageSelectView.HandleKey(_state, Actions, Key.Escape));
        CollectionAssert.AreEqual(new[] { "" }, _searches);
        Assert.IsNull(FocusManager.FocusedNode);
    }

    [TestMethod]
    public void NoFocus_Down_NavigatesTheList()
    {
        Assert.IsTrue(StageSelectView.HandleKey(_state, Actions, Key.Down));
        CollectionAssert.AreEqual(new[] { "b" }, _selected);
    }
}
