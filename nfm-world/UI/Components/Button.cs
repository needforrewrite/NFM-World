using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI.Components;

public enum ButtonVariant
{
    Default,
    Primary,
    Danger,
    Warning,
    Ghost
}

public enum ButtonSize
{
    Sm,
    Md,
    Lg
}

/// <summary>
/// The base button shared by game views; menu-specific styling lives in MenuButton.
/// </summary>
public static class Button
{
    public static View Create(
        Func<string?> label,
        Action onPress,
        ButtonVariant variant = ButtonVariant.Default,
        Func<bool>? active = null,
        ButtonSize size = ButtonSize.Md,
        bool fullWidth = false,
        bool disabled = false,
        Func<Styles>? style = null,
        Func<TextStyles>? textStyle = null,
        Func<string?>? name = null,
        bool consumeGesture = false
    )
    {
        var theme = UiTheme.Current;

        return Sx.Pressable(
            onPress,
            state =>
            {
                var result = Layout(size).Over(theme.Button(variant, state));
                if (fullWidth)
                    result = result.Over(Sx.Styles(width: 100.Percent()));

                // Over only applies what the caller set, so an override that mentions
                // only, say, MinWidth keeps the variant's padding and border.
                return style is null ? result : result.Over(style());
            },
            state => Sx.Text(
                style: () =>
                {
                    var result = theme.ButtonText(variant, state);

                    return textStyle is null ? result : result.Over(textStyle());
                },
                text: label
            ),
            name,
            selected: active,
            disabled: disabled ? static () => true : null,
            focusable: false,
            routing: consumeGesture ? PressRouting.Consume : PressRouting.Stop
        );
    }

    internal static Styles Layout(ButtonSize size) => Sx.Styles(
        flexDirection: FlexDirection.Row,
        alignItems: Align.Center,
        justifyContent: Justify.Center,
        gap: 6,
        padding: size switch
        {
            ButtonSize.Lg => (14, 24),
            ButtonSize.Sm => (4, 10),
            _ => (8, 20)
        }
    );
}
