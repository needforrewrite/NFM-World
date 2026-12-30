using System.Numerics;
using Maxine.Extensions.Mathematics;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.PluginSystem;

namespace NFMWorld.Reactor;

/// A rich-text leaf drawn as an image instead of glyphs (emoji in a text input).
/// Text keeps the source string it stands for, so character indices (caret,
/// selection) still map onto it one to one; Size is in unscaled style units.
[PluginVisible]
public partial class InlineImageNode : Node, IReceivesTextInvalidation, IRichTextLeaf
{
    [PluginVisible] public override IReadOnlyList<Node> VisualChildren => Array.Empty<Node>();

    public string? Text
    {
        get;
        set
        {
            field = value;
            InvalidateText();
        }
    }

    public IImage? Image
    {
        get;
        set
        {
            field = value;
            InvalidateText();
        }
    }

    public Vector2 Size
    {
        get;
        set
        {
            field = value;
            InvalidateText();
        }
    }

    public void InvalidateText()
    {
        if (VisualParent is IReceivesTextInvalidation invalidation)
            invalidation.InvalidateText();
    }

    string IRichTextLeaf.Text => Text ?? "";
    IImage? IRichTextLeaf.InlineImage => Image;
    Vector2 IRichTextLeaf.InlineSize => Size;

    Color? IRichTextElement.Background => null;
    Color? IRichTextElement.Foreground => null;
    Color? IRichTextElement.Stroke => null;
    FontFamily? IRichTextElement.FontFamily => null;
    float? IRichTextElement.FontSize => null;
    FontStyle? IRichTextElement.FontStyle => null;
    public IReadOnlyList<IRichTextElement> Children { get; }
}
