using System.Numerics;
using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;

namespace NFMWorld.Library.Test;

[TestClass]
[DoNotParallelize]
public class MessageWindowTests
{
    [TestInitialize]
    public void Setup()
    {
        IBackend.Backend = new DummyBackend();
        FocusManager.ClearFocus();
        FocusManager.ClearHover();
    }

    [TestMethod]
    public void ConfirmationDefaultsToCancelAndKeyboardCanChooseConfirm()
    {
        var message = new MessageWindow();
        MessageWindow.MessageResult? result = null;
        message.ShowOKCancel("Confirm", "Continue?", value => result = value);
        Assert.IsTrue(message.HandleKey(Key.Enter));
        Assert.AreEqual(MessageWindow.MessageResult.Cancel, result);
        Assert.IsFalse(message.IsOpen);

        message.ShowOKCancel("Confirm", "Continue?", value => result = value);
        message.HandleKey(Key.Left);
        message.HandleKey(Key.Enter);
        Assert.AreEqual(MessageWindow.MessageResult.OK, result);
    }

    [TestMethod]
    public void CompletingAMessageCanOpenAnotherMessageWithoutClosingIt()
    {
        var message = new MessageWindow();
        message.ShowMessage("First", "First message", _ => message.ShowMessage("Next", "Next message"));
        message.HandleKey(Key.Enter);
        Assert.IsTrue(message.IsOpen);
        message.HandleKey(Key.Escape);
        Assert.IsFalse(message.IsOpen);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void HoverLeavesButtonIdleAndKeepsTheDefaultKeyboardAction(bool onlyOk)
    {
        var message = new MessageWindow();
        var size = new Vector2(800, 600);
        using var mounted = Renderer.Mount(() => Sx.View(
                style: () => Sx.Styles(width: 800, height: 600),
                children: message.BuildUi()
            )
        );
        var root = (View)mounted.Root;
        MessageWindow.MessageResult? result = null;
        if (onlyOk)
            message.ShowMessage("Notice", "Message", value => result = value);
        else
            message.ShowOKCancel("Confirm", "Continue?", value => result = value);
        Renderer.Flush();
        root.LayoutAndRender(size);

        var button = Descendants(message.ActiveView!).Single(node => node.Name == "Message action OK");
        Assert.AreEqual(Theme.MenuFill, button.Styles.BackgroundColor);
        Move(button.LayoutBorderPosition + button.LayoutBorderSize / 2);
        Assert.AreEqual(Theme.MenuHighlight, button.Styles.BackgroundColor);
        Move(new Vector2(2, 2));
        Assert.AreEqual(Theme.MenuFill, button.Styles.BackgroundColor);
        Assert.AreEqual(Theme.MenuBorder, button.Styles.BorderColor);

        message.HandleKey(Key.Enter);
        Assert.AreEqual(onlyOk ? MessageWindow.MessageResult.OK : MessageWindow.MessageResult.Cancel, result);

        void Move(Vector2 point)
        {
            FocusManager.DispatchMouseMove(root, new BaseMouseMoveEvent(point, default, false, false, false));
            Renderer.Flush();
        }
    }

    [TestMethod]
    public void OptionalCheckboxStartsUncheckedAndCanBeToggledFromTheKeyboard()
    {
        var message = new MessageWindow();
        bool? suppressed = null;
        const string label = "Don't show this again";

        message.ShowMessageWithCheckbox("Early build", "Warning", label, value => suppressed = value);
        message.HandleKey(Key.Enter);
        Assert.AreEqual(false, suppressed);

        suppressed = null;
        message.ShowMessageWithCheckbox("Early build", "Warning", label, value => suppressed = value);
        message.HandleKey(Key.Tab);
        message.HandleKey(Key.Space);
        Assert.IsTrue(message.IsOpen);
        Assert.IsNull(suppressed);
        message.HandleKey(Key.Tab);
        message.HandleKey(Key.Enter);
        Assert.IsFalse(message.IsOpen);
        Assert.AreEqual(true, suppressed);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SxDialogBlocksBackgroundAndMouseInvokesTheChosenCallbackOnce(bool withCheckbox)
    {
        var message = new MessageWindow();
        var root = new View { Styles = Sx.Styles(width: 800, height: 600) };
        var background = new View { Styles = Sx.Styles(width: 800, height: 600) };
        var backgroundClicks = 0;
        var callbacks = 0;
        bool? suppressed = null;
        background.MousePressed = _ => backgroundClicks++;
        root.AddChild(background);
        using var mounted = Renderer.Mount(() =>
            {
                root.AddChild(message.BuildUi());

                return root;
            }
        );
        const string checkboxLabel = "Don't show this again";
        if (withCheckbox)
            message.ShowMessageWithCheckbox(
                "Early build",
                "Warning",
                checkboxLabel,
                value =>
                {
                    suppressed = value;
                    callbacks++;
                }
            );
        else
            message.ShowMessage("Update required", "This server uses protocol v2; this build uses protocol v3.", _ => callbacks++);
        Renderer.Flush();
        root.LayoutAndRender(new Vector2(800, 600));
        var dialog = message.ActiveView!;

        if (withCheckbox)
        {
            var label = Descendants(dialog).OfType<Text>().Single(node =>
                node.Children.OfType<TextNode>().Any(text => text.Text == checkboxLabel));
            Click(label);
            Assert.IsTrue(message.IsOpen);
            Assert.IsNull(suppressed);
        }

        var button = Descendants(dialog).Single(node => node.Name == "Message action OK");
        Click(button);
        Assert.AreEqual(1, callbacks);
        Assert.AreEqual(0, backgroundClicks);
        Assert.IsFalse(message.IsOpen);
        if (withCheckbox)
            Assert.AreEqual(true, suppressed);

        void Click(Component target)
        {
            var point = target.LayoutBorderPosition + target.LayoutBorderSize / 2;
            root.DispatchMousePressed(new BaseMouseEvent(point, MouseButton.Primary, MouseButtons.Primary, false, false, false));
            Renderer.Flush();
            root.LayoutAndRender(new Vector2(800, 600));
        }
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
