using System.Numerics;
using NFMWorld.DriverInterface.DriverInterface;

namespace NFMWorld.Reactor;

public interface IRichTextLeaf : IRichTextElement
{
    string Text { get; }

    /// An image drawn in place of this leaf's text, at InlineSize (unscaled style units).
    /// Null draws nothing but still reserves InlineSize, which is how a not-yet-loaded
    /// image holds its place. Default (no InlineSize) means an ordinary text leaf.
    IImage? InlineImage => null;

    Vector2 InlineSize => default;
}
