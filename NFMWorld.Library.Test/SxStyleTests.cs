using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;

namespace NFMWorld.Library.Test;

[TestClass]
public class SxStyleTests
{
    private static readonly Color Red = new(255, 0, 0);
    private static readonly Color Blue = new(0, 0, 255);

    [TestMethod]
    public void Over_LeavesAloneWhatTheOverlayDoesNotMention()
    {
        var result = Sx.Styles(backgroundColor: Red, width: 10).Over(Sx.Styles(width: 20));

        Assert.AreEqual(Red, result.BackgroundColor);
        Assert.AreEqual(20f, result.Width.Value);
    }

    [TestMethod]
    public void Over_RemovesWhatTheOverlayUnsets()
    {
        var box = Sx.Styles(backgroundTopColor: Red, backgroundColor: Blue, width: 10)
            .Over(default(Styles).Unset(Styles.Property.BackgroundTopColor | Styles.Property.Width));
        var text = Sx.TextStyles(strokeColor: Red, fontSize: 20)
            .Over(Sx.TextStyles(foregroundColor: Blue).Unset(TextStyles.Property.StrokeColor));

        Assert.IsNull(box.BackgroundTopColor);
        Assert.AreEqual(MeasurementWidthHeight.Undefined, box.Width);
        Assert.AreEqual(Blue, box.BackgroundColor);
        Assert.IsNull(text.StrokeColor);
        Assert.AreEqual(Blue, text.ForegroundColor);
        Assert.AreEqual(20f, text.FontSize);
    }

    [TestMethod]
    public void Over_MergingOverlaysFirstGivesTheSameResult()
    {
        var below = Sx.Styles(backgroundColor: Red, opacity: 0.5f);
        var removes = default(Styles).Unset(Styles.Property.BackgroundColor | Styles.Property.Opacity);
        var setsAgain = Sx.Styles(backgroundColor: Blue);

        var merged = below.Over(removes.Over(setsAgain));

        Assert.AreEqual(below.Over(removes).Over(setsAgain).BackgroundColor, merged.BackgroundColor);
        Assert.AreEqual(Blue, merged.BackgroundColor);
        Assert.IsNull(merged.Opacity);
    }

    [TestMethod]
    public void Shorthands_FillEverySideButGiveWayToTheSingleProperty()
    {
        var style = Sx.Styles(
            padding: (8, 12),
            paddingLeft: 3,
            margin: (1, 2, 3, 4),
            inset: (null, 0),
            border: 2,
            gap: 5,
            borderRadius: 6
        );

        Assert.AreEqual(
            (8f, 12f, 8f, 3f),
            (style.PaddingTop.Value, style.PaddingRight.Value, style.PaddingBottom.Value, style.PaddingLeft.Value)
        );
        Assert.AreEqual(
            (1f, 2f, 3f, 4f),
            (style.MarginTop.Value, style.MarginRight.Value, style.MarginBottom.Value, style.MarginLeft.Value)
        );
        Assert.AreEqual(MeasurementMarginPosition.Undefined, style.Top, "A null side has to stay unset.");
        Assert.AreEqual(0f, style.Left.PointValue);
        Assert.AreEqual(2f, style.BorderLeft?.Value);
        Assert.AreEqual(5f, style.GapRow.Value);
        Assert.AreEqual(5f, style.GapColumn.Value);
        Assert.AreEqual((CornerRadius)6, style.BorderBottomRightRadius);
    }

    [TestMethod]
    public void Equality_SeesUnsetProperties()
    {
        var plain = default(Styles);
        var removing = plain.Unset(Styles.Property.Opacity);

        Assert.AreNotEqual(plain, removing);
        Assert.AreEqual(removing, plain.Unset(Styles.Property.Opacity));
        Assert.AreEqual(removing.GetHashCode(), plain.Unset(Styles.Property.Opacity).GetHashCode());
    }

    [TestMethod]
    public void Resolved_FillsDefaultsWithoutTouchingSetFields()
    {
        var resolved = Sx.Styles(flexDirection: FlexDirection.Column).Resolved;

        Assert.AreEqual(FlexDirection.Column, resolved.FlexDirection);
        Assert.AreEqual(Align.Stretch, resolved.AlignItems);
        Assert.IsNull(resolved.BackgroundColor);
        Assert.AreEqual(12f, default(TextStyles).Resolved.FontSize);
    }
}
