using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI.Components;

/// <summary>The menus' button, which the keyboard can reach.</summary>
public static class MenuButton
{
    public static View Create(
        Func<string?> label,
        Action onPress,
        ButtonVariant variant = ButtonVariant.Default,
        Func<bool>? active = null,
        ButtonSize size = ButtonSize.Md,
        bool disabled = false,
        Func<string?>? name = null,
        Func<Styles>? style = null,
        Func<TextStyles>? textStyle = null,
        bool keyboardNavigation = true
    )
    {
        var theme = UiTheme.Current;

        return Sx.Pressable(
            onPress,
            state =>
            {
                var result = Button.Layout(size).Over(theme.MenuButton(variant, state));

                return style is null ? result : result.Over(style());
            },
            state => Sx.Text(
                style: () =>
                {
                    var result = theme.MenuButtonText(variant, state);

                    return textStyle is null ? result : result.Over(textStyle());
                },
                text: label
            ),
            name,
            selected: active,
            disabled: disabled ? static () => true : null,
            focusable: keyboardNavigation && !disabled
        );
    }
}
