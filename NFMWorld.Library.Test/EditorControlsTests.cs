using System.Numerics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using SignalsDotnet;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class EditorControlsTests
{
    [TestInitialize]
    public void Setup()
    {
        IBackend.Backend = new DummyBackend();
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
    }

    [TestCleanup]
    public void Cleanup()
    {
        Renderer.Flush();
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
    }

    [TestMethod]
    public void Modal_ReopeningCreatesLiveFieldsAndReleasesClosedFields()
    {
        var open = new Signal<bool>(false);
        var value = new Signal<string>("first");
        var fontSize = new Signal<float>(11);
        TextInput? field = null;
        using var mounted = Renderer.Mount(() => EditorControls.Modal(
                () => open.Value,
                () => EditorControls.DialogPanel(() =>
            [
                field = EditorControls.Field(
                    () => value.Value,
                    text => value.Value = text,
                    textStyle: () => Sx.TextStyles(fontSize: fontSize.Value)
                )
            ]
                )
            )
        );
        Assert.IsNull(field);
        open.Value = true;
        Renderer.Flush();
        Assert.IsNotNull(field);
        var first = field;
        open.Value = false;
        Renderer.Flush();
        value.Value = "second";
        fontSize.Value = 14;
        Renderer.Flush();
        Assert.AreEqual("first", first.Text);
        Assert.AreEqual(11, first.TextStyles.FontSize);
        open.Value = true;
        Renderer.Flush();
        Assert.AreNotSame(first, field);
        Assert.AreEqual("second", field.Text);
        value.Value = "third";
        fontSize.Value = 16;
        Renderer.Flush();
        Assert.AreEqual("third", field.Text);
        Assert.AreEqual("first", first.Text);
        Assert.AreEqual(16, field.TextStyles.FontSize);
        Assert.AreEqual(11, first.TextStyles.FontSize);
    }

    [TestMethod]
    [DataRow(EditorTabAppearance.Flat)]
    [DataRow(EditorTabAppearance.Rounded)]
    public void DocumentTab_ClosingDoesNotSelectTheDocument(EditorTabAppearance appearance)
    {
        var selections = 0;
        var closes = 0;
        using var mounted = Renderer.Mount(() => Sx.View(
                style: () => Sx.Styles(width: 400, height: 100, alignItems: Align.FlexStart),
                children: EditorControls.DocumentTab(
                    () => "Document",
                    () => false,
                    () => selections++,
                    () => closes++,
                    appearance,
                    style: () => Sx.Styles(height: 32)
                )
            )
        );
        var root = (View)mounted.Root;
        root.LayoutAndRender(new Vector2(400, 100));
        var tab = (View)root.Children.Single();
        var close = tab.Children.OfType<View>().First();
        if (appearance == EditorTabAppearance.Rounded)
            close = tab.Children.OfType<View>().Skip(1).First();
        var center = close.LayoutBorderPosition + close.LayoutBorderSize / 2;
        root.DispatchMousePressed(new BaseMouseEvent(center, MouseButton.Primary, MouseButtons.Primary, false, false, false));
        Assert.AreEqual(1, closes);
        Assert.AreEqual(0, selections, "The close press must not bubble to the document tab.");
    }

    [TestMethod]
    [DataRow(false, 32f)]
    [DataRow(true, 22f)]
    public void Dropdown_OptionsUseRequestedDensityAndRemainClickable(bool compact, float rowHeight)
    {
        var selected = 0;
        using var mounted = Renderer.Mount(() => Sx.View(
                style: () => Sx.Styles(width: 240, height: 200, flexDirection: FlexDirection.Column),
                children: Controls.Dropdown(
                    () => ["First", "Second", "Third"],
                    () => selected,
                    index => selected = index,
                    compact: compact,
                    compactOptions: compact
                )
            )
        );
        var root = (View)mounted.Root;
        var size = new Vector2(240, 200);
        root.LayoutAndRender(size);
        var trigger = (View)root.Children.Single();
        var center = trigger.LayoutBorderPosition + trigger.LayoutBorderSize / 2;
        root.DispatchMousePressed(new BaseMouseEvent(center, MouseButton.Primary, MouseButtons.Primary, false, false, false));
        Renderer.Flush();
        root.LayoutAndRender(size);

        var position = new Vector2(15, trigger.LayoutBorderPosition.Y + trigger.LayoutBorderSize.Y + 1 + rowHeight * 1.5f);
        var row = FocusManager.HitTestChain(root, position).Single(node => node.Name == "Second");
        Assert.AreEqual(rowHeight, row.LayoutBorderSize.Y, 0.01f);
        root.DispatchMousePressed(new BaseMouseEvent(position, MouseButton.Primary, MouseButtons.Primary, false, false, false));
        Assert.AreEqual(1, selected);
    }

    [TestMethod]
    [DataRow(1f)]
    [DataRow(480f / 720f)]
    public void DocumentTabs_ScrollWithWheelAndDragWithoutSelectingATab(float scale)
    {
        IBackend.Backend.Graphics.Scale = scale;
        var selected = -1;
        var closes = 0;
        var tabs = new Signal<int[]>([0]);
        ScrollView strip = null!;
        using var mounted = Renderer.Mount(() => Sx.View(
                style: () => Sx.Styles(width: 400, height: 30, flexDirection: FlexDirection.Row),
                children:
            [
                strip = EditorControls.ScrollableDocumentTabs(
                    Sx.For(
                        each: () => tabs.Value,
                        row: (tab, _) => EditorControls.DocumentTab(
                            () => $"Stage {tab}",
                            () => selected == tab,
                            () => selected = tab,
                            () => closes++
                        )
                    )
                ),
                Sx.View(style: () => Sx.Styles(width: 26, flexShrink: 0))
            ]
            )
        );
        var root = (View)mounted.Root;
        var size = new Vector2(400, 30) * scale;
        root.LayoutAndRender(size);
        Assert.AreEqual(0f, strip.ScrollableWidth);
        Assert.AreEqual(strip.LayoutPaddingSize.Y, strip.LayoutContentSize.Y, 0.01f);

        tabs.Value = [.. Enumerable.Range(0, 8)];
        Renderer.Flush();
        root.LayoutAndRender(size);
        Assert.IsTrue(strip.ScrollableWidth > 120);
        Assert.AreEqual(0f, strip.ScrollableHeight);
        Assert.AreEqual(6f, strip.LayoutPaddingSize.Y - strip.LayoutContentSize.Y, 0.01f);

        var wheel = new BaseMouseWheelEvent(
            new Vector3(0, -120, 0),
            new Vector2(30, 8),
            MouseButtons.None,
            false,
            false,
            false
        );
        Assert.IsTrue(root.DispatchMouseScrolled(wheel));
        Assert.AreEqual(120f, strip.ScrollLeft, 0.01f);
        Assert.IsTrue(root.DispatchMouseScrolled(wheel with { Delta = -wheel.Delta }));
        Assert.AreEqual(0f, strip.ScrollLeft, 0.01f);

        root.LayoutAndRender(size);
        var bottom = strip.LayoutPaddingPosition.Y + strip.LayoutPaddingSize.Y;
        var start = new Vector2(25, bottom - 3);
        root.DispatchMousePressed(new BaseMouseEvent(start, MouseButton.Primary, MouseButtons.Primary, false, false, false));
        root.DispatchMouseDragged(
            new BaseMouseDragEvent(
                start,
                new Vector2(size.X - 1, bottom + 15),
                (byte)MouseButton.Primary,
                MouseButtons.Primary,
                false,
                false,
                false
            )
        );
        Assert.AreEqual(strip.ScrollableWidth, strip.ScrollLeft, 0.01f);
        Assert.AreEqual(-1, selected);
        Assert.AreEqual(0, closes);

        root.LayoutAndRender(size);
        root.DispatchMousePressed(
            new BaseMouseEvent(
                new Vector2(30, 8),
                MouseButton.Primary,
                MouseButtons.Primary,
                false,
                false,
                false
            )
        );
        Assert.IsTrue(selected > 0);

        tabs.Value = [0];
        Renderer.Flush();
        root.LayoutAndRender(size);
        Assert.AreEqual(0f, strip.ScrollableWidth);
        Assert.AreEqual(0f, strip.ScrollLeft);
        Assert.AreEqual(strip.LayoutPaddingSize.Y, strip.LayoutContentSize.Y, 0.01f);
    }
}
