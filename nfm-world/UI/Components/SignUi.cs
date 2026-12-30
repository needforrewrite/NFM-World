using System.Numerics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.UI.Components;

/// <summary>A checkered area. <paramref name="fraction"/> fills it from the left, over the empty shades.</summary>
internal sealed class CheckerView(Color first, Color second, int rows = 2, Func<float>? fraction = null) : View
{
    protected override void Paint(in Canvas canvas)
    {
        if (canvas.Height <= 0 || canvas.Width <= 0)
            return;
        var cell = canvas.Height / rows;
        var width = canvas.Width / cell;
        var columns = (int)MathF.Ceiling(width - 0.01f);

        if (fraction is null)
        {
            canvas.Checker(0, 0, columns, rows, cell, width / columns, first, second);

            return;
        }

        canvas.Checker(0, 0, columns, rows, cell, width / columns, SignPalette.EmptyLight, SignPalette.EmptyDark);
        canvas.Checker(0, 0, columns, rows, cell, Math.Clamp(fraction(), 0, 1) * width / columns, first, second);
    }
}

/// <summary>The signboard parts the menus are built from.</summary>
internal static class SignUi
{
    public const float RowHeight = 47;
    public const float RowGap = 7;

    /// <summary>Where the text of rows and titles at the left edge starts.</summary>
    public const float Inset = 44;

    private static readonly Color TailShade = SignPalette.SelectedDark with { A = 130 };

    /// <summary>A screen or page title in the logo's lettering.</summary>
    public static Text Title(Func<string> text, float size = 52, Func<Styles>? layout = null) => Sx.Text(
        style: () => Signs.Title(size),
        layout: () => Sx.Styles(flexShrink: 0, pointerEvents: false).Over(layout?.Invoke() ?? default),
        text: text
    );

    /// <summary>A small heading inside a panel.</summary>
    public static Text Heading(Func<string> text, float size = 18, Func<Styles>? layout = null) => Sx.Text(
        style: () => Signs.Label(size, SignPalette.LogoLight, 1.5f),
        layout: () => Sx.Styles(flexShrink: 0).Over(layout?.Invoke() ?? default),
        text: text
    );

    /// <summary>Body text with an ink edge, readable straight over the 3D scene.</summary>
    public static TextStyles Caption(float size = 15) => Sx.TextStyles(
        fontSize: size,
        fontStyle: FontStyle.Bold,
        foregroundColor: new Color(255, 255, 255),
        strokeColor: SignPalette.Ink,
        strokeWidth: 2
    );

    /// <summary>The checkered end of a board. Goes into a positioned board as a child.</summary>
    public static View Tail(float width = 66, int rows = 3, float right = 14) => new CheckerView(
        TailShade,
        Theme.Transparent,
        rows
    )
    {
        Styles = Sx.Styles(position: Position.Absolute, inset: (0, right, 0, null), width: width, pointerEvents: false)
    };

    /// <summary>A menu row standing out from the left edge of the screen; the selected one reaches further.</summary>
    public static View Row(
        Func<string> label,
        Func<bool> selected,
        Action onPress,
        Action onEnter,
        string name,
        bool disabled = false,
        object? extra = null
    )
    {
        var row = Sx.Pressable(
            onPress,
            state => UiThemes.Board(
                disabled ? SignPalette.QuietTop : state.Selected ? SignPalette.SelectedTop : SignPalette.BoardTop,
                disabled ? SignPalette.Quiet : state.Selected ? SignPalette.Selected : SignPalette.Board,
                10
            ).Over(
                Sx.Styles(
                    position: Position.Relative,
                    alignItems: Align.Center,
                    gapColumn: 12,
                    // The outline of the left side stays off screen.
                    marginLeft: -4,
                    paddingLeft: Inset + 2,
                    paddingRight: 20,
                    height: RowHeight,
                    width: state.Selected && !disabled ? 425 : 375,
                    flexShrink: 0
                )
            ),
            state => new object?[]
            {
                Sx.Show(() => state.Selected && !disabled, () => Tail()),
                Sx.Text(
                    style: () => disabled
                        ? Signs.Label(27, SignPalette.Dim)
                        : state.Selected ? Signs.Label(27, SignPalette.Ink) : Signs.Label(27, outline: 2),
                    layout: () => Sx.Styles(flexGrow: 1),
                    text: label
                ),
                extra
            },
            () => name,
            selected,
            disabled ? static () => true : null,
            focusable: false
            );
        row.MouseEntered += _ => onEnter();

        return row;
    }

    /// <summary>A panel under a board with its title. <paramref name="action"/> sits at the end of that board.</summary>
    public static View Panel(
        Func<string> title,
        Func<Styles>? style,
        object? action = null,
        Func<string?>? name = null,
        params object?[] children
        ) => Sx.View(
            name: name,
            style: () =>
            {
                var result = PanelStyle.Over(Sx.Styles(flexDirection: FlexDirection.Column));

                return style is null ? result : result.Over(style());
            },
            children: [Header(title, action), .. children]
        );

    public static Styles PanelStyle { get; } = Sx.Styles(
        backgroundColor: SignPalette.Panel,
        border: 2,
        borderColor: SignPalette.Ink,
        cutTopRight: 12
    );

    /// <summary>A list row: a quiet board that lights up, and turns light when selected.</summary>
    public static Styles RowBoard(bool selected, bool hot) => selected
        ? UiThemes.Board(SignPalette.SelectedTop, SignPalette.Selected)
        : hot
            ? UiThemes.Board(SignPalette.BoardTop, SignPalette.Board)
            : UiThemes.Board(SignPalette.QuietTop, SignPalette.Quiet);

    /// <summary>The title board of a panel. A panel with padding passes it as <paramref name="bleed"/>.</summary>
    public static View Header(
        Func<string> title,
        object? action = null,
        (float Vertical, float Horizontal) bleed = default
    ) => Sx.View(
        style: () => Sx.Styles(
            position: Position.Relative,
            margin: (-bleed.Vertical, -bleed.Horizontal, 0, -bleed.Horizontal),
            height: 34,
            flexShrink: 0,
            alignItems: Align.Center,
            justifyContent: Justify.SpaceBetween,
            padding: (0, action is null ? 90 : 96, 0, 14),
            gapColumn: 10,
            backgroundColor: SignPalette.Board,
            cutTopRight: 11
        ),
        children:
        [
            Tail(78, 3, 0),
            Sx.Text(
                style: () => Signs.Label(20, outline: 1.5f),
                layout: () => Sx.Styles(flexShrink: 0),
                text: title
            ),
            action
        ]
    );

    /// <summary>A key hint or other small print.</summary>
    public static TextStyles Hint { get; } = Sx.TextStyles(fontSize: 12, foregroundColor: SignPalette.Dim);

    /// <summary>An ON/OFF board. The state's selection is whether it is on.</summary>
    public static View Switch(Interaction state) => Sx.View(
        style: () => UiThemes.Board(
            state.Selected ? SignPalette.SelectedTop : SignPalette.QuietTop,
            state.Selected ? SignPalette.Selected : SignPalette.Quiet
        ).Over(
            Sx.Styles(
                position: Position.Relative,
                width: 82,
                height: 30,
                flexShrink: 0,
                alignItems: Align.Center,
                paddingLeft: state.Selected ? 13 : 23,
                borderColor: state.Hot ? SignPalette.SelectedTop : SignPalette.Ink
            )
        ),
        children:
        [
            Sx.Show(() => state.Selected, () => Tail(26, 3, 8)),
            Sx.Text(
                style: () => Signs.Label(17, state.Selected ? SignPalette.Ink : SignPalette.Dim),
                text: () => state.Selected ? "ON" : "OFF"
            )
        ]
    );

    /// <summary>Taken and free places as a row of slanted marks, with the numbers beside them.</summary>
    public static View Places(int taken, int total) => Sx.View(
        style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 8, flexShrink: 0),
        children:
        [
            new PlaceMarks(taken, total)
            {
                Styles = Sx.Styles(width: Math.Min(total * 13, 66), height: 14, flexShrink: 0)
            },
            Sx.Text(
                style: () => Sx.TextStyles(fontSize: 12, fontStyle: FontStyle.Bold, foregroundColor: SignPalette.Pale),
                text: () => $"{taken}/{total}"
            )
        ]
    );

    private sealed class PlaceMarks(int taken, int total) : Component
    {
        protected override void Paint(in Canvas canvas)
        {
            if (total <= 0)
                return;
            var pitch = canvas.Width / total;
            var slant = MathF.Min(3, pitch * 0.3f);
            var width = pitch - slant - 1;

            for (var i = 0; i < total; i++)
            {
                var x = i * pitch;
                ReadOnlySpan<Vector2> mark =
                [
                    new(x + slant, 0), new(x + slant + width, 0), new(x + width, canvas.Height), new(x, canvas.Height)
                ];
                canvas.FillPolygon(mark, i < taken ? SignPalette.LogoLight : SignPalette.EmptyDark);
            }
        }
    }

    /// <summary>A checkered bar in an ink frame.</summary>
    public static View Meter(Func<float> fraction, float height = 18, bool damage = false) => Sx.View(
        style: () => Sx.Styles(
            position: Position.Relative,
            width: 100.Percent(),
            height: height,
            flexShrink: 0,
            border: 2,
            borderColor: SignPalette.Ink,
            backgroundColor: SignPalette.Ink
        ),
        children: new CheckerView(
            damage ? SignPalette.DamageDark : SignPalette.PowerDark,
            damage ? SignPalette.DamageLight : SignPalette.PowerLight,
            2,
            fraction
        )
        {
            Styles = Sx.Styles(width: 100.Percent(), height: 100.Percent())
        }
    );
}
