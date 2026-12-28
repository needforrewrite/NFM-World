using System.Numerics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using SignalsDotnet;

namespace NFMWorld.Library.Test;

/// <summary>Subtree contexts and themes, control states, and the warnings about input that goes nowhere.</summary>
[TestClass]
[DoNotParallelize]
public class SxControlsTests
{
    private static readonly SxContext<string> Name = new("outside");
    private readonly List<string> _messages = [];

    [TestInitialize]
    public void Setup()
    {
        IBackend.Backend = new DummyBackend();
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
        UiDiagnostics.Sink = _messages.Add;
    }

    [TestCleanup]
    public void Cleanup()
    {
        Renderer.Flush();
        UiDiagnostics.Sink = null;
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
    }

    [TestMethod]
    public void Context_ReachesContentThatMountsLater()
    {
        var open = new Signal<bool>(false);
        var items = new Signal<IReadOnlyList<string>>([]);
        var page = new Signal<int>(0);
        var tick = new Signal<int>(0);
        List<string> branch = [], rows = [], pages = [], slot = [], accessor = [];

        using var mounted = Renderer.Mount(() => Sx.View(
                children:
            [
                Name.Provide(
                    "inside",
                    () => Sx.View(
                        name: () => { _ = tick.Value; accessor.Add(Name.Current); return null; },
                        children:
                        [
                            Sx.Show(() => open.Value, () => { branch.Add(Name.Current); return Sx.View(); }),
                            Sx.For(() => items.Value, (_, _) => { rows.Add(Name.Current); return Sx.View(); }),
                            Sx.Switch(
                                page,
                                new Dictionary<int, Func<Node>>(),
                                () => { pages.Add(Name.Current); return Sx.View(); }
                            ),
                            (Func<object?>)(() => { _ = tick.Value; slot.Add(Name.Current); return Sx.View(); })
                        ]
                    )
                ),
                Sx.Show(() => open.Value, () => { branch.Add(Name.Current); return Sx.View(); })
            ]
            )
        );

        open.Value = true;
        items.Value = ["row"];
        page.Value = 1;
        tick.Value = 1;
        Renderer.Flush();

        CollectionAssert.AreEquivalent(new[] { "inside", "outside" }, branch);
        CollectionAssert.AreEqual(new[] { "inside" }, rows);
        CollectionAssert.AreEqual(new[] { "inside", "inside" }, pages);
        CollectionAssert.AreEqual(new[] { "inside", "inside" }, slot);
        CollectionAssert.AreEqual(new[] { "inside", "inside" }, accessor);
        Assert.AreEqual("outside", Name.Current);
    }

    [TestMethod]
    public void Theme_ChangesSharedControlsOnlyInItsSubtree()
    {
        var green = new Color(0, 255, 0);
        var theme = UiThemes.Editor with { Button = (_, _) => Sx.Styles(backgroundColor: green) };
        View? themed = null, plain = null;

        using var mounted = Renderer.Mount(() => Sx.View(
                children:
            [
                UiTheme.Provide(theme, () => themed = Button.Create(() => "Themed", () => { })),
                plain = Button.Create(() => "Plain", () => { })
            ]
            )
        );

        Assert.AreEqual(green, themed!.Styles.BackgroundColor);
        Assert.AreEqual(Theme.Surface, plain!.Styles.BackgroundColor);
    }

    [TestMethod]
    public void Pressable_StylesFollowHoverPressAndSelection()
    {
        var selected = new Signal<bool>(false);
        var style = new StateStyles<Styles>
        {
            Base = Sx.Styles(width: 100, height: 100, opacity: 0.1f),
            Selected = Sx.Styles(opacity: 0.2f),
            Hover = Sx.Styles(opacity: 0.3f),
            SelectedHover = Sx.Styles(opacity: 0.4f),
            Pressed = Sx.Styles(opacity: 0.5f)
        };
        using var mounted = Renderer.Mount(() => Sx.Pressable(() => { }, style, selected: () => selected.Value));
        var root = (View)mounted.Root;
        root.LayoutAndRender(new Vector2(100, 100));

        float? Opacity()
        {
            Renderer.Flush();

            return root.Styles.Opacity;
        }

        Assert.AreEqual(0.1f, Opacity());
        FocusManager.DispatchMouseMove(root, Move(50));
        Assert.AreEqual(0.3f, Opacity());
        selected.Value = true;
        Assert.AreEqual(0.4f, Opacity());
        root.DispatchMousePressed(Press(50));
        Assert.AreEqual(0.5f, Opacity());
        FocusManager.DispatchMouseMove(root, Move(500));
        Assert.AreEqual(0.2f, Opacity(), "Leaving with the button down has to release it.");
    }

    [TestMethod]
    public void Pressable_DisabledIgnoresMouseAndKeyboard()
    {
        var disabled = new Signal<bool>(true);
        var presses = 0;
        using var mounted = Renderer.Mount(() => Sx.View(
                children: Sx.Pressable(
                    () => presses++,
                    _ => Sx.Styles(width: 100, height: 100),
                    disabled: () => disabled.Value
                )
            )
        );
        var root = (View)mounted.Root;
        root.LayoutAndRender(new Vector2(100, 100));
        var navigation = new KeyboardNavigation();

        root.DispatchMousePressed(Press(50));
        navigation.HandleKey(root, Key.Enter);
        Assert.AreEqual(0, presses);

        disabled.Value = false;
        root.DispatchMousePressed(Press(50));
        navigation.HandleKey(root, Key.Enter);
        Assert.AreEqual(2, presses);
    }

    [TestMethod]
    [DataRow(PressRouting.Stop, 0, false)]
    [DataRow(PressRouting.Consume, 0, true)]
    [DataRow(PressRouting.Bubble, 1, false)]
    public void Pressable_RoutesThePress(PressRouting routing, int heardAbove, bool consumed)
    {
        var above = 0;
        using var mounted = Renderer.Mount(() => Sx.View(
                onmousedown: _ => above++,
                children: Sx.Pressable(() => { }, _ => Sx.Styles(width: 100, height: 100), routing: routing)
            )
        );
        var root = (View)mounted.Root;
        root.LayoutAndRender(new Vector2(100, 100));

        Assert.AreEqual(consumed, root.DispatchMousePressed(Press(50)));
        Assert.AreEqual(heardAbove, above);
    }

    [TestMethod]
    public void Diagnostics_ReportAFailingAccessor()
    {
        var broken = new Signal<bool>(false);
        using var mounted = Renderer.Mount(() => Sx.View(
                children: (Func<object?>)(() => broken.Value ? new object() : Sx.View())
            )
        );
        Assert.IsEmpty(_messages);

        broken.Value = true;
        Renderer.Flush();

        Assert.HasCount(1, _messages);
        StringAssert.Contains(_messages[0], "not a Node");
    }

#if DEBUG
    [TestMethod]
    public void Diagnostics_NameAHandlerTurnedOffByAnAncestor()
    {
        using var mounted = Renderer.Mount(() => Sx.View(
                name: () => "overlay",
                style: () => Sx.Styles(width: 100, height: 100, pointerEvents: false),
                children: Sx.View(
                    name: () => "row",
                    style: () => Sx.Styles(width: 100, height: 100),
                    onmousedown: _ => { }
                )
            )
        );
        var root = (View)mounted.Root;
        root.LayoutAndRender(new Vector2(100, 100));

        root.DispatchMousePressed(Press(50));

        Assert.HasCount(1, _messages);
        StringAssert.Contains(_messages[0], "'row'");
        StringAssert.Contains(_messages[0], "'overlay'");
    }

    [TestMethod]
    public void Diagnostics_NameAControlInATreeThatIsOnlyPainted()
    {
        using var mounted = Renderer.Mount(() => Sx.View(
                children: new Painted(Button.Create(() => "Mute", () => { }, name: () => "mute"))
            )
        );
        var root = (View)mounted.Root;

        root.LayoutAndRender(new Vector2(100, 100));
        root.LayoutAndRender(new Vector2(100, 100));

        Assert.HasCount(1, _messages);
        StringAssert.Contains(_messages[0], "'mute'");
    }

    private sealed class Painted(Component content) : Component
    {
        protected override void RenderContent(Vector2 position, Vector2 size) => content.LayoutAndRender(size, position);
    }
#endif

    private static BaseMouseEvent Press(float at) => new(
        new Vector2(at, at),
        MouseButton.Primary,
        MouseButtons.Primary,
        false,
        false,
        false
    );

    private static BaseMouseMoveEvent Move(float at) => new(new Vector2(at, at), MouseButtons.None, false, false, false);
}
