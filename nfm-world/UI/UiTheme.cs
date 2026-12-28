using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;

namespace NFMWorld.UI;

/// <summary>
/// How the shared controls look in one part of the UI. A component reads <see cref="Current"/> once while it
/// builds; <see cref="Provide"/> gives a subtree another theme.
/// </summary>
/// <remarks>
/// Each rule returns the whole style of a part for a control's state, so a theme can change shapes and fonts as
/// well as colours. Callers lay their own layout over it.
/// </remarks>
public sealed record UiTheme
{
    // No fallback object here: UiThemes builds its themes from this type, so it may not be ready yet.
    private static readonly SxContext<UiTheme?> Context = new(null);

    public static UiTheme Current => Context.Current ?? UiThemes.Editor;

    public static TNode Provide<TNode>(UiTheme theme, Func<TNode> build) => Context.Provide(theme, build);

    // ── Colours, by what they are for ─────────────────────────────────

    /// <summary>Headings, and what is selected or switched on.</summary>
    public required Color Accent { get; init; }

    public required Color Text { get; init; }
    public required Color TextMuted { get; init; }

    /// <summary>Text on something hovered or selected.</summary>
    public required Color TextBright { get; init; }

    /// <summary>The surface controls and text sit on.</summary>
    public required Color Panel { get; init; }

    public required Color Border { get; init; }
    public required Color BorderBright { get; init; }

    /// <summary>Covers what is behind a dialog.</summary>
    public required Color Backdrop { get; init; }

    // ── Controls ──────────────────────────────────────────────────────

    /// <summary>Draws a checkbox without a label, in place of the usual box.</summary>
    public Func<Interaction, View>? Switch { get; init; }

    /// <summary>Draws a slider's bar for a 0..1 fraction, in place of the usual thin line.</summary>
    public Func<Func<float>, View>? SliderMeter { get; init; }

    public required Func<ButtonVariant, Interaction, Styles> Button { get; init; }
    public required Func<ButtonVariant, Interaction, TextStyles> ButtonText { get; init; }
    public required Func<ButtonVariant, Interaction, Styles> MenuButton { get; init; }
    public required Func<ButtonVariant, Interaction, TextStyles> MenuButtonText { get; init; }

    public required Func<Interaction, Styles> Tab { get; init; }
    public required Func<Interaction, TextStyles> TabText { get; init; }

    /// <summary>The line under a tab; the flag says the keyboard is on it.</summary>
    public required Func<Interaction, bool, Color> TabMarker { get; init; }

    /// <summary>The box; the flag says the keyboard is on it.</summary>
    public required Func<Interaction, bool, Styles> Checkbox { get; init; }

    public required TextStyles CheckMark { get; init; }
    public required Func<Interaction, TextStyles> CheckboxLabel { get; init; }

    public required Func<Interaction, Styles> SliderRow { get; init; }
    public required Styles SliderTrack { get; init; }
    public required Styles SliderFill { get; init; }
    public required Func<Interaction, Styles> SliderThumb { get; init; }

    /// <summary>The closed dropdown. Selected means it is open.</summary>
    public required Func<Interaction, Styles> Dropdown { get; init; }

    public required Func<Interaction, TextStyles> DropdownText { get; init; }
    public required TextStyles DropdownArrow { get; init; }
    public required Styles DropdownPopup { get; init; }

    /// <summary>Background and text of a list row, for whether it is chosen and whether it is hovered.</summary>
    public required Func<bool, bool, (Color Background, Color Text)> DropdownOption { get; init; }

    public required Func<Interaction, Styles> TextField { get; init; }

    public required Styles Dialog { get; init; }
    public required TextStyles DialogTitle { get; init; }
    public required TextStyles DialogText { get; init; }

    /// <summary>The box of a short message over everything else.</summary>
    public required Styles Notice { get; init; }

    /// <summary>What a dialog changes about the text of its buttons.</summary>
    public TextStyles DialogButtonText { get; init; }
}

public static partial class UiThemes
{
    private static readonly Color White = new(255, 255, 255);

    internal static readonly Color EditorBlue = new(128, 170, 255);
    internal static readonly Color EditorDim = new(130, 155, 195);
    internal static readonly Color EditorText = new(185, 211, 255);
    private static readonly Color EditorPanel = new(12, 22, 42, 220);
    private static readonly Color EditorBorder = new(128, 170, 255, 100);
    private static readonly Color EditorFill = new(22, 42, 80, 145);
    internal static readonly Color EditorHighlight = new(55, 90, 150, 190);

    /// <summary>The plain look of the editors, where function comes first.</summary>
    public static UiTheme Editor { get; } = new()
    {
        Accent = EditorBlue,
        Text = EditorText,
        TextMuted = EditorDim,
        TextBright = new Color(205, 227, 255),
        Panel = EditorPanel,
        Border = EditorBorder,
        BorderBright = new Color(205, 227, 255),
        Backdrop = new Color(3, 8, 20, 180),

        Button = EditorButton,
        ButtonText = (variant, state) => Sx.TextStyles(
            fontSize: 13,
            fontStyle: FontStyle.Bold,
            foregroundColor: state.Disabled ? Theme.TextFaint
            : variant switch
            {
                ButtonVariant.Warning when state.Selected => Theme.Warning,
                ButtonVariant.Ghost when !state.Selected => Theme.TextSecondary,
                _ => Theme.TextPrimary
            }
        ),
        MenuButton = (variant, state) => Sx.Styles(
            backgroundColor: state.Hot || state.Selected ? EditorHighlight : EditorFill,
            border: 1,
            borderColor: state.Hot ? new Color(205, 227, 255)
            : variant == ButtonVariant.Danger ? Theme.DangerBorder : EditorBorder,
            borderRadius: 6,
            opacity: state.Disabled ? 0.5f : 1
        ),
        MenuButtonText = (_, state) => Sx.TextStyles(
            fontSize: 15,
            fontStyle: FontStyle.Plain,
            foregroundColor: state.Hot ? new Color(235, 244, 255) : EditorBlue
        ),

        Tab = state => Sx.Styles(
            padding: (14, 24),
            minWidth: 110,
            backgroundColor: state.Selected ? new Color(22, 42, 80, 220)
            : state.Hot ? new Color(22, 42, 80, 130) : Theme.Transparent
        ),
        TabText = state => Sx.TextStyles(
            fontSize: 14,
            fontStyle: FontStyle.Bold,
            foregroundColor: state.Selected ? new Color(205, 227, 255)
            : state.Hovered ? EditorText : EditorDim
        ),
        TabMarker = (state, highlighted) => highlighted ? new Color(230, 240, 255)
            : state.Selected ? EditorBlue : Theme.Transparent,

        Checkbox = (state, highlighted) => Sx.Styles(
            border: 1,
            borderRadius: 3,
            borderColor: highlighted ? new Color(205, 227, 255)
            : state.Selected ? Theme.Accent
            : new Color(255, 255, 255, state.Hovered ? 128 : 64),
            backgroundColor: state.Selected ? Theme.Accent : new Color(255, 255, 255, state.Hovered ? 41 : 20)
        ),
        CheckMark = Sx.TextStyles(fontSize: 11, fontStyle: FontStyle.Bold, foregroundColor: new Color(20, 20, 40)),
        CheckboxLabel = state => Sx.TextStyles(
            fontSize: 13,
            foregroundColor: new Color(255, 255, 255, state.Selected ? 255 : 178)
        ),

        SliderRow = state => Sx.Styles(
            backgroundColor: state.Focused ? Theme.AccentSoft : Theme.Transparent,
            borderRadius: 4
        ),
        SliderTrack = Sx.Styles(backgroundColor: new Color(255, 255, 255, 38)),
        SliderFill = Sx.Styles(backgroundColor: Theme.Accent),
        SliderThumb = state => Sx.Styles(
            backgroundColor: White,
            border: 2,
            borderColor: state.Focused ? White : Theme.AccentBorder
        ),

        Dropdown = state => Sx.Styles(
            backgroundColor: EditorFill,
            border: 1,
            borderColor: state.Selected || state.Focused ? EditorBlue
            : state.Hovered ? new Color(205, 227, 255) : EditorBorder,
            borderRadius: 6
        ),
        DropdownText = state => Sx.TextStyles(foregroundColor: new Color(255, 255, 255, state.Selected ? 255 : 204)),
        DropdownArrow = Sx.TextStyles(foregroundColor: new Color(255, 255, 255, 128)),
        DropdownPopup = Sx.Styles(
            backgroundColor: new Color(20, 24, 32, 250),
            border: 1,
            borderColor: new Color(255, 255, 255, 38),
            borderRadius: 6
        ),
        DropdownOption = (chosen, hovered) => (
            chosen ? Theme.AccentSoft : hovered ? new Color(255, 255, 255, 20) : Theme.Transparent,
            chosen ? Theme.Accent : new Color(255, 255, 255, hovered ? 255 : 204)
        ),

        TextField = state => Sx.Styles(
            backgroundColor: Theme.Surface,
            border: 1,
            borderColor: state.Focused ? Theme.AccentBorder : Theme.SurfaceBorder,
            borderRadius: 6
        ),

        Dialog = Sx.Styles(
            backgroundColor: EditorPanel,
            border: 2,
            borderColor: EditorBlue,
            borderRadius: 8
        ),
        DialogTitle = Sx.TextStyles(fontSize: 26, fontFamily: FontFamily.Adventure, foregroundColor: EditorBlue),
        DialogText = Sx.TextStyles(fontSize: 14, foregroundColor: EditorText),
        Notice = Sx.Styles(backgroundColor: EditorPanel, borderRadius: 8),
        DialogButtonText = Sx.TextStyles(fontSize: 13, fontStyle: FontStyle.Plain, foregroundColor: EditorText)
    };

    private static Styles EditorButton(ButtonVariant variant, Interaction state)
    {
        var (idle, hover, border) = variant switch
        {
            ButtonVariant.Primary => (Theme.Surface, Theme.AccentSoftStrong, Theme.AccentBorder),
            ButtonVariant.Danger => (Theme.DangerSoft, Theme.DangerSoftStrong, Theme.DangerBorder),
            ButtonVariant.Warning => (Theme.WarningSoft, Theme.WarningSoftStrong, Theme.WarningBorder),
            _ when state.Selected => (Theme.AccentSoft, Theme.AccentSoftStrong, Theme.AccentBorder),
            ButtonVariant.Ghost => (Theme.Transparent, Theme.SurfaceHover, Theme.Transparent),
            _ => (Theme.Surface, Theme.SurfaceHover, Theme.SurfaceBorder)
        };

        return Sx.Styles(
            backgroundColor: state.Hovered ? hover : idle,
            border: 1,
            borderColor: border,
            borderRadius: 6
        );
    }
}
