using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI.Components;

/// <summary>A menu tab, with optional host-owned navigation.</summary>
public static class MenuTab
{
    public static View Create(
        Func<string?> label,
        Func<bool> active,
        Action onPress,
        Func<string?>? name = null,
        Func<bool>? highlighted = null,
        bool keyboardNavigation = true,
        Func<Styles>? style = null,
        Func<TextStyles>? textStyle = null,
        Func<Key, bool>? handleKey = null
    )
    {
        var theme = UiTheme.Current;

        return Sx.Pressable(
            onPress,
            state =>
            {
                var result = Sx.Styles(
                    position: Position.Relative,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center
                ).Over(theme.Tab(state));

                return style is null ? result : result.Over(style());
            },
            state => new object?[]
            {
                Sx.Text(
                    text: label,
                    style: () =>
                    {
                        var result = theme.TabText(state);

                        return textStyle is null ? result : result.Over(textStyle());
                    }
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        inset: (null, 0, 0, 0),
                        height: 3,
                        backgroundColor: theme.TabMarker(state, state.Focused || highlighted?.Invoke() == true),
                        pointerEvents: false
                    )
                )
            },
            name,
            selected: active,
            focusable: keyboardNavigation,
            routing: PressRouting.Bubble,
            handleKey: handleKey,
            preferred: active
            );
    }
}
