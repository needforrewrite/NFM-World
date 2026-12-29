namespace NFMWorld.Reactor.Sx;

/// <summary>One provided value and everything provided around it.</summary>
internal sealed record ContextFrame(object Key, object? Value, ContextFrame? Parent);

/// <summary>
/// A value for a whole subtree, so that shared components can read it without every caller passing it along.
/// </summary>
/// <remarks>
/// <see cref="Current"/> is right while a component builds and inside its accessors, including in branches and
/// rows that mount later. In an event handler there is no subtree: read the value while building and capture it.
/// </remarks>
public sealed class SxContext<T>(T fallback)
{
    /// <summary>The innermost provided value, or the fallback outside every <see cref="Provide"/>.</summary>
    public T Current
    {
        get
        {
            for (var frame = Renderer.CurrentContext; frame is not null; frame = frame.Parent)
                if (ReferenceEquals(frame.Key, this))
                    return (T)frame.Value!;

            return fallback;
        }
    }

    /// <summary>
    /// Builds a subtree that sees <paramref name="value"/>. It has to be built inside
    /// <paramref name="build"/>: a node made earlier has already read the outer value.
    /// </summary>
    public TNode Provide<TNode>(T value, Func<TNode> build)
        => Renderer.RunInContext(new ContextFrame(this, value, Renderer.CurrentContext), build);
}
