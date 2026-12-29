using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;

namespace NFMWorld.UI;

public static partial class UiThemes
{
    /// <summary>The menus and the race: signboards and lettering from the logo.</summary>
    public static UiTheme World { get; } = new()
    {
        Accent = SignPalette.LogoLight,
        Text = SignPalette.Pale,
        TextMuted = SignPalette.Dim,
        TextBright = new Color(255, 255, 255),
        Panel = SignPalette.Panel,
        Border = SignPalette.Ink,
        BorderBright = SignPalette.SelectedTop,
        Backdrop = new Color(8, 16, 44, 170),
        Switch = SignUi.Switch,
        SliderMeter = fraction => new CheckerView(SignPalette.PowerDark, SignPalette.PowerLight, 2, fraction),

        Button = SignButton,
        ButtonText = (variant, state) => SignButtonText(variant, state, 15),
        MenuButton = SignButton,
        MenuButtonText = (variant, state) => SignButtonText(variant, state, 17),

        Tab = state => Board(
            state.Selected ? SignPalette.SelectedTop : state.Hot ? SignPalette.BoardTop : SignPalette.QuietTop,
            state.Selected ? SignPalette.Selected : state.Hot ? SignPalette.Board : SignPalette.Quiet
        ).Over(Sx.Styles(padding: (7, 18), minWidth: 104)),
        TabText = state => Lettering(16, state.Selected),
        TabMarker = (_, highlighted) => highlighted ? new Color(255, 255, 255) : Theme.Transparent,

        Checkbox = (state, highlighted) => Sx.Styles(
            border: 2,
            borderColor: highlighted || state.Hovered ? SignPalette.SelectedTop : SignPalette.Ink,
            backgroundColor: state.Selected ? SignPalette.Selected : SignPalette.Field
        ),
        CheckMark = Sx.TextStyles(fontSize: 11, fontStyle: FontStyle.Bold, foregroundColor: SignPalette.Ink),
        CheckboxLabel = state => Sx.TextStyles(
            fontSize: 13,
            foregroundColor: state.Selected || state.Hot ? new Color(255, 255, 255) : SignPalette.Pale
        ),

        SliderRow = _ => default,
        SliderTrack = Sx.Styles(borderRadius: 0, overflow: Overflow.Visible, backgroundColor: SignPalette.EmptyDark),
        SliderFill = default,
        SliderThumb = state => Sx.Styles(
            borderRadius: 0,
            backgroundColor: state.Focused ? SignPalette.SelectedTop : new Color(255, 255, 255),
            border: 2,
            borderColor: SignPalette.Ink
        ),

        // One size, whether or not the caller asks for the compact one.
        Dropdown = state => ButtonBoard(false, state.Hot || state.Selected).Over(Sx.Styles(padding: (4, 12), minHeight: 30)),
        DropdownText = _ => Sx.TextStyles(
            fontSize: 14,
            fontStyle: FontStyle.Bold,
            foregroundColor: new Color(255, 255, 255)
        ),
        DropdownArrow = Sx.TextStyles(fontSize: 14, foregroundColor: SignPalette.SelectedTop),
        DropdownPopup = Sx.Styles(backgroundColor: SignPalette.Field, border: 2, borderColor: SignPalette.Ink),
        DropdownOption = (chosen, hovered) => (
            chosen ? SignPalette.Selected : hovered ? SignPalette.Board : Theme.Transparent,
            chosen ? SignPalette.Ink : hovered ? new Color(255, 255, 255) : SignPalette.Pale
        ),

        TextField = state => Sx.Styles(
            backgroundColor: SignPalette.Field,
            border: 2,
            borderColor: state.Focused ? SignPalette.Selected : SignPalette.Board
        ),

        Dialog = Sx.Styles(
            backgroundColor: SignPalette.Panel,
            border: 3,
            borderColor: SignPalette.Ink,
            cutTopRight: 16
        ),
        Notice = Sx.Styles(
            backgroundColor: SignPalette.Panel,
            border: 2,
            borderColor: SignPalette.Ink,
            cutTopRight: 10
        ),
        DialogTitle = Signs.Title(30),
        DialogText = Sx.TextStyles(fontSize: 14, foregroundColor: SignPalette.Pale)
    };

    /// <summary>A signboard: two shades, an ink outline and the top-right corner cut off.</summary>
    internal static Styles Board(Color top, Color bottom, float cut = 8) => Sx.Styles(
        backgroundTopColor: top,
        backgroundColor: bottom,
        border: 2,
        borderColor: SignPalette.Ink,
        cutTopRight: cut
    );

    /// <summary>White outlined lettering, or plain ink on a selected (light) board.</summary>
    internal static TextStyles Lettering(float size, bool onLight)
        => onLight ? Signs.Label(size, SignPalette.Ink) : Signs.Label(size, outline: 1.5f);

    private static bool Light(ButtonVariant variant, Interaction state)
        => variant is ButtonVariant.Primary or ButtonVariant.Warning || state.Selected;

    /// <summary>The board of an ordinary button; a light one is the main or the switched-on choice.</summary>
    internal static Styles ButtonBoard(bool light, bool hot) => light
        ? hot
            ? Board(new Color(208, 225, 255), new Color(160, 193, 255))
            : Board(SignPalette.SelectedTop, SignPalette.Selected)
        : hot ? Board(SignPalette.HotTop, SignPalette.Hot) : Board(SignPalette.BoardTop, SignPalette.Board);

    private static Styles SignButton(ButtonVariant variant, Interaction state)
    {
        var hot = state.Hot;
        var faded = Sx.Styles(opacity: state.Disabled ? 0.5f : 1);

        if (variant is ButtonVariant.Default or ButtonVariant.Primary || variant != ButtonVariant.Warning && state.Selected)
            return ButtonBoard(Light(variant, state), hot).Over(faded);

        var (top, bottom) = variant switch
        {
            ButtonVariant.Warning => hot
                ? (new Color(255, 226, 140), new Color(255, 196, 74))
                : (new Color(255, 211, 104), new Color(240, 174, 44)),
            ButtonVariant.Danger => hot
                ? (new Color(232, 104, 82), new Color(204, 74, 54))
                : (new Color(200, 80, 62), new Color(164, 54, 42)),
            _ => hot ? (SignPalette.BoardTop, SignPalette.Board) : (SignPalette.QuietTop, SignPalette.Quiet)
        };

        return Board(top, bottom).Over(faded);
    }

    private static TextStyles SignButtonText(ButtonVariant variant, Interaction state, float size)
        => Lettering(size, Light(variant, state));
}
