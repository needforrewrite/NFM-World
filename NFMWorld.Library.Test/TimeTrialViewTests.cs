using System.Numerics;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Routes;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class TimeTrialViewTests
{
    [TestInitialize]
    public void Setup() => IBackend.Backend = new DummyBackend();

    [TestMethod]
    public void HubShowsTheSelectedBoardAndRoutesGhostSelectionPlayAndWatch()
    {
        var state = new TimeTrialState
        {
            Picker =
            {
                Collections = { Value = ["nfm1", "nfm2"] },
                Collection = { Value = "nfm2" },
                Stages =
                {
                    Value = [new("nfm2/1_introductory", "Introduction"), new("nfm2/2_letthedream", "Let the Dream Begin")]
                },
                Selected = { Value = "nfm2/1_introductory" }
            },
            Ghosts =
            {
                Value =
                [
                    new TimeTrialGhostRow(-1, "Your best", 900, true, Local: true),
                    new TimeTrialGhostRow(42, "racer", 800, false, Rank: 1)
                ]
            },
            StageName = { Value = "Introduction" },
            CarName = { Value = "Radical One" },
            StageReady = { Value = true },
            SelectedGhosts = { Value = 1 }
        };
        var toggled = 0;
        var watched = 0;
        var played = 0;
        var pickerOpened = 0;
        string? chosenStage = null;
        bool? online = null;
        var actions = new TimeTrialView.Actions(
            Picker: new StageSelectView.Actions(
                CollectionSelected: collection => state.Picker.Collection.Value = collection,
                StageSelected: stage => chosenStage = state.Picker.Selected.Value = stage,
                SearchChanged: _ => { },
                Confirm: () => { },
                Back: () => { },
                SourceSelected: value => online = state.Picker.OnlineSource.Value = value,
                OnlineSearch: _ => { }
            ),
            MoreStages: () => { },
            ChangeCar: () => pickerOpened++,
            ToggleGhost: id => toggled = id,
            WatchGhost: id => watched = id,
            Play: () => played++,
            Back: () => { }
        );
        using var mounted = Renderer.Mount(() => TimeTrialView.Build(state, actions));

        Assert.IsFalse(Descendants(mounted.Root).Any(node => node.Name == "Time trial stages"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial toggle ghost 42"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial watch ghost 42"));

        var root = (Component)mounted.Root;
        var preview = Find(root, "Time trial stage preview");
        var board = Find(root, "Time trial leaderboard");
        var controls = Find(root, "Time trial controls");

        foreach (var viewport in new[] { new Vector2(1280, 720), new Vector2(640, 360) })
        {
            root.LayoutAndRender(viewport);
            Assert.AreEqual(0f, preview.LayoutBorderPosition.X, 0.5f);
            Assert.AreEqual(viewport.X, board.LayoutBorderPosition.X + board.LayoutBorderSize.X, 0.5f);
            Assert.AreEqual(viewport.Y, controls.LayoutBorderPosition.Y + controls.LayoutBorderSize.Y, 0.5f);
            Assert.IsLessThan(viewport.Y / 2, board.LayoutBorderSize.Y);

            Click(root, "Time trial change stage");
            root.LayoutAndRender(viewport);
            var browser = Find(root, "Time trial stages");
            Assert.AreEqual(0f, browser.LayoutBorderPosition.X, 0.5f);
            Assert.IsGreaterThan(0f, Find(root, "Stage select list").LayoutBorderSize.Y);
            Assert.IsLessThan(controls.LayoutBorderPosition.Y, browser.LayoutBorderPosition.Y + browser.LayoutBorderSize.Y);
            Assert.IsLessThan(viewport.Y, browser.LayoutBorderSize.Y);
            TimeTrialView.HandleKey(state, actions, Key.Enter);
            Renderer.Flush();
            Assert.IsFalse(state.Picker.BrowserOpen.Value);
            Assert.AreEqual(0, played);
        }

        Click(mounted.Root, "Time trial toggle ghost 42");
        Assert.AreEqual(42, toggled);
        Click(mounted.Root, "Time trial watch ghost -1");
        Assert.AreEqual(-1, watched);
        Click(mounted.Root, "Time trial change car");
        TimeTrialView.HandleKey(state, actions, Key.C);
        Assert.AreEqual(2, pickerOpened);
        TimeTrialView.HandleKey(state, actions, Key.Right);
        Assert.AreEqual("nfm2/2_letthedream", chosenStage);
        TimeTrialView.HandleKey(state, actions, Key.Down);
        Assert.AreEqual(true, online);
        TimeTrialView.HandleKey(state, actions, Key.Down);
        Assert.AreEqual(false, online);
        Assert.AreEqual("nfm1", state.Picker.Collection.Value);
        Click(root, "Time trial change stage");
        Click(root, "Stage select source online");
        Assert.AreEqual(true, online);
        Click(root, "Stage row nfm2/1_introductory");
        Assert.AreEqual("nfm2/1_introductory", chosenStage);
        Assert.IsFalse(state.Picker.BrowserOpen.Value);
        Click(root, "Time trial race");
        Assert.AreEqual(1, played);

        state.StageReady.Value = false;
        Click(mounted.Root, "Time trial race");
        TimeTrialView.HandleKey(state, actions, Key.Enter);
        Assert.AreEqual(1, played);
    }

    private static void Click(Node root, string name)
    {
        Find(root, name).MousePressed!.Invoke(default);
        Renderer.Flush();
    }

    private static Component Find(Node root, string name) => Descendants(root).Single(node => node.Name == name);

    private static IEnumerable<Component> Descendants(Node root)
    {
        if (root is Component component)

            yield return component;

        foreach (var child in root.VisualChildren)

        foreach (var descendant in Descendants(child))

            yield return descendant;
    }
}
