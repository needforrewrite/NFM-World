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
            Stages = { Value = [new TimeTrialStageOption("nfm2/1_introductory", "Introduction")] },
            Ghosts =
            {
                Value =
                [
                    new TimeTrialGhostRow(-1, "Your best", 900, true, Local: true),
                    new TimeTrialGhostRow(42, "racer", 800, false, Rank: 1)
                ]
            },
            SelectedStage = { Value = "nfm2/1_introductory" },
            StageName = { Value = "Introduction" },
            CarName = { Value = "Radical One" },
            StageReady = { Value = true },
            SelectedGhosts = { Value = 1 }
        };
        var toggled = 0;
        var watched = 0;
        var played = 0;
        var pickerOpened = 0;
        bool? online = null;
        var actions = new TimeTrialView.Actions(
            StageSelected: _ => { },
            SearchChanged: _ => { },
            OnlineSearch: _ => { },
            MoreStages: () => { },
            SourceSelected: value => online = value,
            ChangeCar: () => pickerOpened++,
            ToggleGhost: id => toggled = id,
            WatchGhost: id => watched = id,
            Play: () => played++,
            Back: () => { }
        );
        using var mounted = Renderer.Mount(() => TimeTrialView.Build(state, actions));

        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial stage nfm2/1_introductory"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial toggle ghost 42"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial watch ghost 42"));

        var root = (Component)mounted.Root;
        var browser = Find(root, "Time trial stages");
        var preview = Find(root, "Time trial stage preview");
        var board = Find(root, "Time trial leaderboard");

        foreach (var viewport in new[] { new Vector2(1280, 720), new Vector2(640, 360) })
        {
            root.LayoutAndRender(viewport);
            Assert.IsGreaterThan(viewport.X * 0.4f, preview.LayoutBorderSize.X);
            Assert.IsTrue(browser.LayoutBorderPosition.X + browser.LayoutBorderSize.X < preview.LayoutBorderPosition.X);
            Assert.IsTrue(preview.LayoutBorderPosition.X + preview.LayoutBorderSize.X < board.LayoutBorderPosition.X);
        }

        Click(mounted.Root, "Time trial toggle ghost 42");
        Assert.AreEqual(42, toggled);
        Click(mounted.Root, "Time trial watch ghost -1");
        Assert.AreEqual(-1, watched);
        Click(mounted.Root, "Time trial change car");
        TimeTrialView.HandleKey(state, actions, Key.C);
        Assert.AreEqual(2, pickerOpened);
        Click(mounted.Root, "Time trial source online");
        Assert.AreEqual(true, online);
        Click(mounted.Root, "Time trial race");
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
