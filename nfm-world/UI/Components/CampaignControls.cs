using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

/// <summary>Cards, chips and tiles of the campaign editor and its picker.</summary>
internal static class CampaignControls
{
    public static readonly Color Bright = new(205, 227, 255);
    public static readonly Color Dim = UiThemes.EditorDim;
    public static readonly Color CardBorder = new(128, 170, 255, 50);
    private static readonly Color Idle = new(22, 42, 80, 110);
    private static readonly Color IdleHover = new(34, 58, 104, 190);
    private static readonly Color Selected = new(38, 72, 136, 230);
    private static readonly Color SelectedHover = new(46, 84, 156, 240);

    public static Styles Box(Color background, Color border, float radius) => Sx.Styles(
        backgroundColor: background,
        borderTop: 1,
        borderBottom: 1,
        borderLeft: 1,
        borderRight: 1,
        borderColor: border,
        borderRadius: radius
    );

    /// <summary>Background and border of anything that can be switched on.</summary>
    public static Styles Toggled(bool on, bool hot, float radius) => Box(
        on ? hot ? SelectedHover : Selected : hot ? IdleHover : Idle,
        hot ? Bright : on ? UiThemes.EditorBlue : CardBorder,
        radius
    );

    /// <summary>A clickable box; <paramref name="style"/> is told whether it is hovered or focused.</summary>
    public static View Pressable(Action press, Func<bool, Styles> style, string? name, params object?[] children)
    {
        var hovered = new Signal<bool>(false);
        var focused = new Signal<bool>(false);

        return KeyboardNavigation.Bind(
            Sx.View(
                name: () => name,
                style: () => style(hovered.Value || focused.Value),
                onmousedown: e =>
                {
                    e.StopPropagation();
                    press();
                },
                onmouseenter: _ => hovered.Value = true,
                onmouseleave: _ => hovered.Value = false,
                children: children
            ),
            key =>
            {
                if (key is not (Key.Enter or Key.Space))
                    return false;
                press();

                return true;
            },
            value => focused.Value = value
        );
    }

    public static Node Label(string text, float size = 12, Color? color = null, bool bold = false) => Sx.Text(
        style: () => Sx.TextStyles(
            fontSize: size,
            fontStyle: bold ? FontStyle.Bold : FontStyle.Plain,
            foregroundColor: color ?? Bright
        ),
        layout: () => Sx.Styles(flexShrink: 0),
        text: () => text
    );

    /// <summary>Text that wraps to the width it is given.</summary>
    public static Node Paragraph(string text, float size = 11, Color? color = null, bool center = false) => Sx.Text(
        style: () => Sx.WrappingText(
            fontSize: size,
            foregroundColor: color ?? Dim,
            horizontalAlignment: center ? TextHorizontalAlignment.Center : TextHorizontalAlignment.Left
        ),
        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
        text: () => text
    );

    public static Node Command(string label, Action press, string? name = null, bool primary = false) => Pressable(
        press,
        hot => (primary
            ? Box(hot ? new Color(92, 140, 235) : new Color(62, 106, 200), hot ? Bright : UiThemes.EditorBlue, 6)
            : Toggled(false, hot, 6)).Over(
                Sx.Styles(
                    height: 28,
                    flexShrink: 0,
                    paddingLeft: 12,
                    paddingRight: 12,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center
                )
            ),
        name ?? "Campaign action " + label,
        Label(label, 12, primary ? new Color(255, 255, 255) : Bright, bold: true)
    );

    /// <summary>A square button for one glyph.</summary>
    public static Node Icon(string glyph, Action press, string name, bool danger = false) => Pressable(
        press,
        hot => (danger && hot ? Box(Theme.DangerSoftStrong, Theme.Danger, 5) : Toggled(false, hot, 5)).Over(
            Sx.Styles(width: 24, height: 22, flexShrink: 0, alignItems: Align.Center, justifyContent: Justify.Center)
        ),
        name,
        Label(glyph, danger ? 15 : 11)
    );

    public static Node Chip(string label, bool on, Action<bool> set, string? name = null) => Pressable(
        () => set(!on),
        hot => Toggled(on, hot, 12).Over(
            Sx.Styles(height: 24, flexShrink: 0, paddingLeft: 11, paddingRight: 11, alignItems: Align.Center)
        ),
        name,
        Label(label, 12, on ? new Color(255, 255, 255) : Dim)
    );

    public static Node Card(string title, string? hint, IEnumerable<Node?> content, Node? action = null, bool wide = false)
        => Sx.View(
            style: () => Box(new Color(12, 22, 42, 225), CardBorder, 10).Over(
                Sx.Styles(
                    // Two cards share a row when both fit.
                    width: wide ? 100.Percent() : 420,
                    flexGrow: 1,
                    flexShrink: wide ? 0 : 1,
                    minWidth: 0,
                    flexDirection: FlexDirection.Column,
                    gapRow: 10,
                    paddingTop: 14,
                    paddingBottom: 16,
                    paddingLeft: 16,
                    paddingRight: 16
                )
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, alignItems: Align.Center, gapColumn: 10),
                    children:
                    [
                        Sx.View(
                            style: () => Sx.Styles(
                                flexGrow: 1,
                                width: 0,
                                minWidth: 0,
                                flexDirection: FlexDirection.Column,
                                gapRow: 2
                            ),
                            children: [Label(title, 13, UiThemes.EditorBlue, bold: true), hint is null ? null : Paragraph(hint)]
                        ),
                        action
                    ]
                ),
                .. content
            ]
        );
}
