using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

public static class MessageDialog
{
    public sealed record ActionButton(string Label, Action OnPress);

    public static View Build(string title, string message, IReadOnlyList<ActionButton> buttons, Signal<int> selected)
        => Build(title, () => message, buttons, index => selected.Value == index);

    public static View Build(
        string title,
        Func<string> message,
        IReadOnlyList<ActionButton> buttons,
        Func<int, bool> isKeyboardSelected,
        Node? option = null,
        Action? onPointerEnter = null
    )
    {
        var theme = UiTheme.Current;

        return Sx.View(
            name: () => "Message dialog " + title,
            style: () => Sx.Styles(
                position: Position.Absolute,
                inset: 0,
                zIndex: 10000,
                alignItems: Align.Center,
                justifyContent: Justify.Center,
                backgroundColor: theme.Backdrop
            ),
            onmousedown: e => e.StopPropagation(),
            children: Sx.View(
                style: () => theme.Dialog.Over(
                    Sx.Styles(
                        width: 90.Percent(),
                        maxWidth: 500,
                        maxHeight: 90.Percent(),
                        minHeight: 0,
                        flexDirection: FlexDirection.Column,
                        padding: 28,
                        gapRow: 20,
                        overflow: Overflow.Scroll
                    )
                ),
                children:
                [
                    Sx.Text(
                        style: () => Sx.WrappingText().Over(theme.DialogTitle),
                        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                        text: () => title
                    ),
                    Sx.Text(
                        style: () => Sx.WrappingText().Over(theme.DialogText),
                        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                        text: message
                    ),
                    option,
                    Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexDirection: FlexDirection.Row,
                            flexWrap: Wrap.Wrap,
                            justifyContent: Justify.FlexEnd,
                            gapColumn: 10,
                            gapRow: 8
                        ),
                        children: buttons.Select((button, index) =>
                            {
                                var node = MenuButton.Create(
                                    () => button.Label,
                                    button.OnPress,
                                    active: () => isKeyboardSelected(index),
                                    style: () => Sx.Styles(
                                        minWidth: 90,
                                        borderColor: isKeyboardSelected(index) ? theme.BorderBright : null
                                    ),
                                    textStyle: () => theme.DialogButtonText,
                                    name: () => "Message action " + button.Label
                                );
                                node.MouseEntered += _ => onPointerEnter?.Invoke();

                                return node;
                            }
                        ).ToArray()
                    )
                ]
            )
        );
    }
}
