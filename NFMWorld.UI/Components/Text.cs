using System.Diagnostics;
using System.Numerics;
using Maxine.Extensions.Mathematics;
using Microsoft.UI.Reactor.Layout;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using ObservableCollections;

namespace NFMWorld.Reactor;

public enum BreakType
{
    None,
    Word,
    Character
}

public enum OverflowBehavior
{
    None,
    Stretch,
    ContinueVertically,
    ContinueHorizontally
}

public interface IReceivesTextInvalidation
{
    public void InvalidateText();
}

/// <summary>
/// A text element. Inside of Text, only other Text and <see cref="TextNode"/> can be nested. Nested <see cref="Text"/>
/// and <see cref="TextNode"/> inherit the styles from their parent elements.
/// </summary>
public class Text : Component, IRichTextContainer, IReceivesTextInvalidation
{
    protected bool Invalidated { get; private set; } = true;
    public ComplexTextMetrics.RichTextContainer? LaidOutComplexText;

    public override bool DebugIsContentfulNode => true;

    public ComponentChildCollection Children { get; }

    IEnumerable<IRichTextElement> IRichTextContainer.Children => Children.OfType<IRichTextElement>();

    public override IReadOnlyList<Node> VisualChildren { get; }

    // ── Visual children API ────────────────────────────────────────────
    public override bool CanHaveChildren => true;
    public override void AddChild(Node child) => Children.Add(child);
    public override void InsertAt(int index, Node child) => Children.Insert(index, child);
    public override void RemoveAt(int index) => Children.RemoveAt(index);

    Color? IRichTextElement.Background => Styles.BackgroundColor;
    private TextStyles ResolvedStyles => TextStyles.Resolved;

    Color? IRichTextElement.Foreground => ResolvedStyles.ForegroundColor;
    Color? IRichTextElement.Stroke => ResolvedStyles.StrokeColor;
    FontFamily? IRichTextElement.FontFamily => ResolvedStyles.FontFamily;
    float? IRichTextElement.FontSize => ResolvedStyles.FontSize;
    FontStyle? IRichTextElement.FontStyle => ResolvedStyles.FontStyle;

    public Text()
    {
        Children = new ComponentChildCollection(this);
        VisualChildren = Children;

        Children.CollectionChanged += OnChildrenChanged;

        NodeInternal.MeasureFunction += Measure;
    }

    private void OnChildrenChanged(in NotifyCollectionChangedEventArgs<Node> e)
    {
        InvalidateText();
    }

    public TextStyles TextStyles
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                InvalidateText();
            }
        }
    } = new();

    public string? TextContent
    {
        set
        {
            if (Children is [TextNode textNode])
            {
                textNode.Text = value;
            }
            else
            {
                while (Children.Count > 0)
                {
                    RemoveAt(0);
                }

                AddChild(new TextNode { Text = value });
            }
        }
    }

    protected override void OnStylesChanged()
    {
        base.OnStylesChanged();
        InvalidateText();
    }

    private YogaSize Measure(
        YogaNode node,
        float availableWidth,
        YogaMeasureMode widthMode,
        float availableHeight,
        YogaMeasureMode heightMode
    )
    {
        RelayoutText(new Vector2(availableWidth, availableHeight), out var width, out var height);

        return new YogaSize(width, height);
    }

    /// <summary>Whether this text uses <see cref="MeasureCustom"/> instead of rich-text layout.</summary>
    protected virtual bool CustomLayout => false;

    /// <summary>Lets a specialized text host supply its own measurement without rich-text layout.</summary>
    protected virtual bool MeasureCustom(Vector2 size, out float width, out float height)
    {
        width = 0;
        height = 0;

        return false;
    }

    [ClientOnly]
    protected void RelayoutText(Vector2 size, out float width, out float height)
    {
        if (MeasureCustom(size, out width, out height))
        {
            LaidOutComplexText = new ComplexTextMetrics.RichTextContainer(
                Array.Empty<ComplexTextMetrics.PositionedRichText>(),
                new Vector2(width, height)
            );
            Invalidated = false;

            return;
        }

        var flattened = ComplexTextMetrics.FlattenText(Children.OfType<IRichTextElement>());

        var resolved = ResolvedStyles;
        var font = new Font(resolved.FontFamily!.Value, resolved.FontStyle!.Value, resolved.FontSize!.Value);

        if (resolved.OverflowBehavior is not OverflowBehavior.Stretch and not OverflowBehavior.None
            && resolved.BreakType is not BreakType.None)
        {
            flattened = ComplexTextMetrics.LayoutText(
                font,
                flattened,
                new Vector2(size.X, size.Y),
                resolved.BreakType!.Value,
                resolved.OverflowBehavior!.Value,
                G.Scale
            );
        }

        var measurements = ComplexTextMetrics.MeasureRichText(flattened, font, G.Scale);

        width = measurements.Size.X;
        height = measurements.Size.Y;

        LaidOutComplexText = measurements;

        Invalidated = false;
    }

    protected virtual void OnInvalidated()
    {
    }

    [ClientOnly]
    protected override void RenderBackground(Vector2 position, Vector2 size)
    {
        base.RenderBackground(position, size);
    }

    protected override void OnScaleChanged()
    {
        base.OnScaleChanged();

        OnInvalidated();
        RelayoutText(LayoutContentSize, out _, out _);
    }

    protected override bool OnPostLayout()
    {
        base.OnPostLayout();

        var resolved = ResolvedStyles;

        if (!CustomLayout
            && HasNewLayout
            && resolved.OverflowBehavior is not Reactor.OverflowBehavior.Stretch and not Reactor.OverflowBehavior.None
            && resolved.BreakType is not Reactor.BreakType.None)
        {
            Invalidated = true;
            HasNewLayout = false;
        }

        if (Invalidated)
        {
            OnInvalidated();
            RelayoutText(LayoutContentSize, out _, out _);

            return true;
        }

        return false;
    }

    /// <summary>How far a line shorter than the widest one moves to follow the alignment.</summary>
    private float LineOffset(float lineY, TextHorizontalAlignment alignment)
    {
        if (alignment == TextHorizontalAlignment.Left || LaidOutComplexText is not { } layout)
            return 0;
        var right = 0f;

        foreach (var element in layout.Elements)
            if (element.Position.Y == lineY)
                right = MathF.Max(right, element.Position.X + element.Size.X);
        var slack = MathF.Max(0, layout.Size.X - right);

        return alignment == TextHorizontalAlignment.Center ? slack / 2 : slack;
    }

    [ClientOnly]
    protected override void RenderContent(Vector2 position, Vector2 size)
    {
        base.RenderContent(position, size);

        Debug.Assert(LaidOutComplexText != null, "Complex text layout should have been calculated in RelayoutText method.");

        if (LaidOutComplexText.Value.Elements.Count == 0)
        {
            return;
        }

        var resolved = ResolvedStyles;
        var basePosition = (Vector2)position;
        ComplexTextMetrics.AlignBounds(
            LaidOutComplexText.Value.Size,
            (int)size.X,
            (int)size.Y,
            resolved.HorizontalAlignment!.Value,
            resolved.VerticalAlignment!.Value,
            ref basePosition.X,
            ref basePosition.Y
        );

        foreach (var element in LaidOutComplexText.Value.Elements)
        {
            G.SetFont(element.Font with { Size = (element.FontSize ?? resolved.FontSize!.Value) });

            if ((element.Background ?? Styles.BackgroundColor) is { } background)
            {
                G.SetColor(background);
                G.FillRect((int)basePosition.X, (int)basePosition.Y, (int)element.Size.X, (int)element.Size.Y);
            }

            float yOff = 0;

            if (resolved.VerticalAlignment == TextVerticalAlignment.Center)
            {
                yOff = (G.GetFontMetrics().LineHeight / 2.0f);
            }
            else if (resolved.VerticalAlignment == TextVerticalAlignment.Top)
            {
                yOff = G.GetFontMetrics().LineHeight;
            }

            int x = (int)(basePosition.X
                          + element.Position.X
                          + LineOffset(
                              element.Position.Y,
                              resolved.HorizontalAlignment
                                  .Value
                          ));
            int y = (int)(basePosition.Y + (element.Position.Y) + yOff);

            if (element.InlineSize != default)
            {
                // y is the text baseline: the image sits on it, dropping a fifth of
                // its height below for the descent. A null image is a pending load
                // reserving its space.
                if (element.InlineImage is { } inlineImage)
                {
                    if (inlineImage is IAnimatedImage animated)
                        inlineImage = animated.FrameAt(System.Environment.TickCount64);
                    G.DrawImage(
                        inlineImage,
                        x,
                        (int)(y - element.Size.Y * 0.8f),
                        (int)element.Size.X,
                        (int)element.Size.Y
                    );
                }

                continue;
            }

            var foreground = element.Foreground ?? resolved.ForegroundColor!.Value;
            var stroke = element.Stroke ?? resolved.StrokeColor;
            var strokeWidth = resolved.StrokeWidth!.Value * G.Scale;

            if (resolved.LowerColor is { } lower)
                SplitText.Draw(element.Text, x, y, foreground, lower, stroke, strokeWidth);
            else
            {
                G.SetColor(foreground);

                if (stroke is { } outline)
                    G.DrawStringOutlined(element.Text, x, y, outline, strokeWidth);
                else
                    G.DrawString(element.Text, x, y);
            }
        }
    }

    public void InvalidateText()
    {
        Invalidated = true;
        NodeInternal.MarkDirty();
    }
}
