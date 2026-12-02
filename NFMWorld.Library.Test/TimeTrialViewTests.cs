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
            Cars = { Value = [new TimeTrialCarOption("nfmm/radicalone", "Radical One")] },
            Ghosts =
            {
                Value =
                [
                    new TimeTrialGhostRow(-1, "Your best", 900, null, true, Local: true),
                    new TimeTrialGhostRow(42, "racer", 800, null, false)
                ]
            },
            SelectedStage = { Value = "nfm2/1_introductory" },
            SelectedCar = { Value = "nfmm/radicalone" },
            StageName = { Value = "Introduction" },
            CarName = { Value = "Radical One" },
            HasBoard = { Value = true },
            SelectedGhosts = { Value = 1 }
        };
        var toggled = 0;
        var watched = 0;
        var played = 0;
        string? car = null;
        bool? online = null;
        using var mounted = Renderer.Mount(() => TimeTrialView.Build(
                state,
                new TimeTrialView.Actions(
                    StageSelected: _ => { },
                    SearchChanged: _ => { },
                    OnlineSearch: _ => { },
                    SourceSelected: value => online = value,
                    CarSelected: value => car = value,
                    ToggleGhost: id => toggled = id,
                    WatchGhost: id => watched = id,
                    Play: () => played++,
                    Back: () => { }
                )
            )
        );

        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial stage nfm2/1_introductory"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial car nfmm/radicalone"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial toggle ghost 42"));
        Assert.IsTrue(Descendants(mounted.Root).Any(node => node.Name == "Time trial watch ghost 42"));

        Click(mounted.Root, "Time trial toggle ghost 42");
        Assert.AreEqual(42, toggled);
        Click(mounted.Root, "Time trial watch ghost -1");
        Assert.AreEqual(-1, watched);
        Click(mounted.Root, "Time trial car nfmm/radicalone");
        Assert.AreEqual("nfmm/radicalone", car);
        Click(mounted.Root, "Time trial source online");
        Assert.AreEqual(true, online);
        Click(mounted.Root, "Time trial race");
        Assert.AreEqual(1, played);
    }

    private static void Click(Node root, string name)
    {
        Descendants(root).Single(node => node.Name == name).MousePressed!.Invoke(default);
        Renderer.Flush();
    }

    private static IEnumerable<Component> Descendants(Node root)
    {
        if (root is Component component)

            yield return component;

        foreach (var child in root.VisualChildren)

        foreach (var descendant in Descendants(child))

            yield return descendant;
    }
}
