using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Reactor;

/// <summary>
/// A Yoga style. Every field is nullable and null means "not set", so one style can be
/// merged onto another (the styled components, hover states) without its unset fields
/// overwriting anything. The web defaults live in <see cref="Resolved"/>, applied in one
/// place when the style is pushed into Yoga.
/// </summary>
[Style]
[StyleShorthand("inset", nameof(Top), nameof(Right), nameof(Bottom), nameof(Left), Sides = true)]
[StyleShorthand("margin", nameof(MarginTop), nameof(MarginRight), nameof(MarginBottom), nameof(MarginLeft), Sides = true)]
[StyleShorthand(
    "padding",
    nameof(PaddingTop),
    nameof(PaddingRight),
    nameof(PaddingBottom),
    nameof(PaddingLeft),
    Sides = true
)]
[StyleShorthand("border", nameof(BorderTop), nameof(BorderRight), nameof(BorderBottom), nameof(BorderLeft), Sides = true)]
[StyleShorthand("gap", nameof(GapRow), nameof(GapColumn))]
[StyleShorthand(
    "borderRadius",
    nameof(BorderTopLeftRadius),
    nameof(BorderTopRightRadius),
    nameof(BorderBottomRightRadius),
    nameof(BorderBottomLeftRadius)
)]
public partial struct Styles()
{
    /// <summary>
    /// CSS: visibility - Controls whether the element is visible (visible/hidden/collapsed)
    /// </summary>
    [StyleDefault("Reactor.Visibility.Visible")]
    public Visibility? Visibility;

    /// <summary>
    /// CSS: opacity - Sets the transparency level (0.0 = fully transparent, 1.0 = fully opaque)
    /// </summary>
    [StyleDefault("1f")] public float? Opacity;

    // https://css-tricks.com/snippets/css/a-guide-to-flexbox/
    /// <summary>
    /// CSS: direction - Establishes the main-axis (ltr/rtl/inherit)
    /// </summary>
    [StyleDefault("Reactor.Direction.Ltr")]
    public Direction? Direction;

    /// <summary>
    /// CSS: flex-direction - Establishes the main-axis (row/column/row-reverse/column-reverse)
    /// </summary>
    [StyleDefault("Reactor.FlexDirection.Row")]
    public FlexDirection? FlexDirection;

    /// <summary>
    /// CSS: justify-content - Defines alignment along the main axis
    /// </summary>
    [StyleDefault("Justify.FlexStart")] public Justify? JustifyContent;

    /// <summary>
    /// CSS: align-items - Defines default alignment for all children along the cross axis
    /// </summary>
    [StyleDefault("Align.Stretch")] public Align? AlignItems;

    /// <summary>
    /// CSS: align-self - Allows a child to override the default cross-axis alignment
    /// </summary>
    [StyleDefault("Align.Auto")] public Align? AlignSelf;

    /// <summary>
    /// CSS: align-content - Aligns flex container's lines when there is extra space in the cross-axis
    /// </summary>
    [StyleDefault("Align.Stretch")] public Align? AlignContent;

    /// <summary>
    /// CSS: position - Sets how an element is positioned (static/relative/absolute/fixed)
    /// </summary>
    [StyleDefault("Reactor.Position.Static")]
    public Position? Position;

    /// <summary>
    /// CSS: flex-wrap - Controls whether flex items wrap onto multiple lines (nowrap/wrap/wrap-reverse)
    /// </summary>
    [StyleDefault("Wrap.NoWrap")] public Wrap? FlexWrap;

    /// <summary>
    /// CSS: overflow - Controls what happens to content that is too big to fit (visible/hidden/scroll)
    /// </summary>
    [StyleDefault("Reactor.Overflow.Visible")]
    public Overflow? Overflow;

    /// <summary>
    /// CSS: display - Defines the display type of the element (flex/none/block)
    /// </summary>
    [StyleDefault("Reactor.Display.Flex")] public Display? Display;

    /// <summary>
    /// CSS: box-sizing - Defines how width/height calculations include padding/border (content-box/border-box)
    /// </summary>
    [StyleDefault("Reactor.BoxSizing.BorderBox")]
    public BoxSizing? BoxSizing;

    /// <summary>
    /// CSS: flex - Shorthand for flex-grow, flex-shrink, and flex-basis combined
    /// </summary>
    public float? Flex;

    /// <summary>
    /// CSS: flex-grow - Defines the ability for a flex item to grow if necessary
    /// </summary>
    public float? FlexGrow;

    /// <summary>
    /// CSS: flex-shrink - Defines the ability for a flex item to shrink if necessary
    /// </summary>
    public float? FlexShrink;

    /// <summary>
    /// CSS: flex-basis - Defines the default size of an element before remaining space is distributed
    /// </summary>
    public MeasurementFlexBasis FlexBasis = MeasurementFlexBasis.Undefined;

    /// <summary>
    /// CSS: left - Specifies the left position of a positioned element
    /// </summary>
    public MeasurementMarginPosition Left = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: top - Specifies the top position of a positioned element
    /// </summary>
    public MeasurementMarginPosition Top = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: right - Specifies the right position of a positioned element
    /// </summary>
    public MeasurementMarginPosition Right = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: bottom - Specifies the bottom position of a positioned element
    /// </summary>
    public MeasurementMarginPosition Bottom = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: margin-top - Sets the top margin space outside the element
    /// </summary>
    public MeasurementMarginPosition MarginTop = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: margin-bottom - Sets the bottom margin space outside the element
    /// </summary>
    public MeasurementMarginPosition MarginBottom = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: margin-left - Sets the left margin space outside the element
    /// </summary>
    public MeasurementMarginPosition MarginLeft = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: margin-right - Sets the right margin space outside the element
    /// </summary>
    public MeasurementMarginPosition MarginRight = MeasurementMarginPosition.Undefined;

    /// <summary>
    /// CSS: padding-top - Sets the top padding space inside the element
    /// </summary>
    public MeasurementPadding PaddingTop = MeasurementPadding.Undefined;

    /// <summary>
    /// CSS: padding-bottom - Sets the bottom padding space inside the element
    /// </summary>
    public MeasurementPadding PaddingBottom = MeasurementPadding.Undefined;

    /// <summary>
    /// CSS: padding-left - Sets the left padding space inside the element
    /// </summary>
    public MeasurementPadding PaddingLeft = MeasurementPadding.Undefined;

    /// <summary>
    /// CSS: padding-right - Sets the right padding space inside the element
    /// </summary>
    public MeasurementPadding PaddingRight = MeasurementPadding.Undefined;

    /// <summary>
    /// CSS: border-top-width - Sets the width of the top border
    /// </summary>
    public Pixels? BorderTop;

    /// <summary>
    /// CSS: border-bottom-width - Sets the width of the bottom border
    /// </summary>
    public Pixels? BorderBottom;

    /// <summary>
    /// CSS: border-left-width - Sets the width of the left border
    /// </summary>
    public Pixels? BorderLeft;

    /// <summary>
    /// CSS: border-right-width - Sets the width of the right border
    /// </summary>
    public Pixels? BorderRight;

    /// <summary>
    /// CSS: column-gap - Sets the gap between columns in a flex container
    /// </summary>
    public MeasurementGap GapColumn = MeasurementGap.Undefined;

    /// <summary>
    /// CSS: row-gap - Sets the gap between rows in a flex container
    /// </summary>
    public MeasurementGap GapRow = MeasurementGap.Undefined;

    /// <summary>
    /// CSS: width - Sets the width of the element
    /// </summary>
    public MeasurementWidthHeight Width = MeasurementWidthHeight.Undefined;

    /// <summary>
    /// CSS: height - Sets the height of the element
    /// </summary>
    public MeasurementWidthHeight Height = MeasurementWidthHeight.Undefined;

    /// <summary>
    /// CSS: min-width - Sets the minimum width of the element
    /// </summary>
    public MeasurementWidthHeight MinWidth = MeasurementWidthHeight.Undefined;

    /// <summary>
    /// CSS: min-height - Sets the minimum height of the element
    /// </summary>
    public MeasurementWidthHeight MinHeight = MeasurementWidthHeight.Undefined;

    /// <summary>
    /// CSS: max-width - Sets the maximum width of the element
    /// </summary>
    public MeasurementWidthHeight MaxWidth = MeasurementWidthHeight.Undefined;

    /// <summary>
    /// CSS: max-height - Sets the maximum height of the element
    /// </summary>
    public MeasurementWidthHeight MaxHeight = MeasurementWidthHeight.Undefined;

    /// <summary>
    /// CSS: aspect-ratio - Sets the preferred aspect ratio for the element (width / height)
    /// </summary>
    public Pixels? AspectRatio;

    public Color? BorderColor = null;
    public Color? BackgroundColor = null;

    /// <summary>
    /// Paints the upper part of a box with a cut corner in this colour, with a hard edge
    /// against <see cref="BackgroundColor"/>. Ignored on a box without one.
    /// </summary>
    public Color? BackgroundTopColor = null;

    /// <summary>
    /// Slices this much off the top-left corner. A box with a cut corner is drawn as a polygon,
    /// with one border width (<see cref="BorderTop"/>) all round, and ignores the corner radii.
    /// </summary>
    public float? CutTopLeft = null;

    /// <summary>Slices this much off the top-right corner, like <see cref="CutTopLeft"/>.</summary>
    public float? CutTopRight = null;
    public CornerRadius? BorderTopLeftRadius;
    public CornerRadius? BorderTopRightRadius;
    public CornerRadius? BorderBottomLeftRadius;
    public CornerRadius? BorderBottomRightRadius;

    /// <summary>
    /// CSS: border-radius (shorthand) - Sets all four corners at once, and reads back
    /// the top-left. The individual corners stay authoritative when set explicitly.
    /// </summary>
    public CornerRadius? BorderRadius
    {
        readonly get => BorderTopLeftRadius;
        set => BorderTopLeftRadius = BorderTopRightRadius = BorderBottomLeftRadius = BorderBottomRightRadius = value;
    }

    /// <summary>
    /// False keeps this node and everything beneath it from being hit: no child can turn it back on.
    /// </summary>
    [StyleDefault("true")] public bool? PointerEvents;

    /// <summary>
    /// CSS: z-index - Controls the paint / hit-test stacking order of the element.
    /// Higher values are hit-tested (and rendered) above lower values, regardless of
    /// tree order. A node's effective z for ordering is the max z-index in its subtree
    /// (so a high-z descendant like a dropdown popup wins over lower-z siblings of an
    /// ancestor). Default 0.
    /// </summary>
    [StyleDefault("0")] public int? ZIndex;
}
