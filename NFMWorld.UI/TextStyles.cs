using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Reactor;

/// <summary>
/// Text styling. Every field is nullable and null means "not set", so one style can be
/// merged onto another without its unset fields overwriting anything. Defaults live in
/// <see cref="Resolved"/> and are applied where the text is laid out and drawn.
/// </summary>
[Style]
public partial struct TextStyles()
{
    /// <summary>Sets the fill color of the text. The default is white.</summary>
    [StyleDefault("new Maxine.Extensions.Mathematics.Color(255, 255, 255)")]
    public Color? ForegroundColor;

    /// <summary>Fills the lower part of every line in this colour, with a hard edge. Null fills it evenly.</summary>
    public Color? LowerColor;

    /// <summary>Sets the stroke color of the text. Null disables the stroke.</summary>
    public Color? StrokeColor;

    /// <summary>How far the stroke reaches out from each glyph, scaled with the rest of the text.</summary>
    [StyleDefault("1f")] public float? StrokeWidth;

    [StyleDefault("DriverInterface.DriverInterface.FontFamily.NotoSans")]
    public FontFamily? FontFamily;

    [StyleDefault("12f")] public float? FontSize;

    [StyleDefault("DriverInterface.DriverInterface.FontStyle.Plain")]
    public FontStyle? FontStyle;

    [StyleDefault("Reactor.BreakType.Word")]
    public BreakType? BreakType;

    [StyleDefault("Reactor.OverflowBehavior.Stretch")]
    public OverflowBehavior? OverflowBehavior;

    [StyleDefault("DriverInterface.DriverInterface.TextHorizontalAlignment.Left")]
    public TextHorizontalAlignment? HorizontalAlignment;

    [StyleDefault("DriverInterface.DriverInterface.TextVerticalAlignment.Top")]
    public TextVerticalAlignment? VerticalAlignment;
}
