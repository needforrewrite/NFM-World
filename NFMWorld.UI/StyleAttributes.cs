namespace NFMWorld.Reactor;

/// <summary>
/// Marks a partial struct as a style. The generator adds its <c>Over</c>, <c>Unset</c>, <c>Resolved</c>,
/// equality and the <c>Sx</c> method of the same name, so adding a property means adding a field.
/// </summary>
/// <remarks>
/// Every public field must be able to say "not set": nullable, or a measurement with an <c>Undefined</c> value.
/// </remarks>
[AttributeUsage(AttributeTargets.Struct)]
internal sealed class StyleAttribute : Attribute;

/// <summary>What <c>Resolved</c> gives a field nothing set, as a C# expression.</summary>
[AttributeUsage(AttributeTargets.Field)]
internal sealed class StyleDefaultAttribute(string expression) : Attribute
{
    public string Expression => expression;
}

/// <summary>An extra <c>Sx</c> parameter that sets several fields at once.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true)]
internal sealed class StyleShorthandAttribute(string name, params string[] fields) : Attribute
{
    public string Name => name;
    public string[] Fields => fields;

    /// <summary>The parameter is a <see cref="Reactor.Sides"/>, and the fields are top, right, bottom and left.</summary>
    public bool Sides { get; init; }
}

/// <summary>
/// A value per side of a box, written <c>8</c>, <c>(vertical, horizontal)</c> or
/// <c>(top, right, bottom, left)</c>. A null side is left unset.
/// </summary>
public readonly record struct Sides(float? Top, float? Right, float? Bottom, float? Left)
{
    public static implicit operator Sides(float all) => new(all, all, all, all);

    public static implicit operator Sides((float? Vertical, float? Horizontal) sides)
        => new(sides.Vertical, sides.Horizontal, sides.Vertical, sides.Horizontal);

    public static implicit operator Sides((float? Top, float? Right, float? Bottom, float? Left) sides)
        => new(sides.Top, sides.Right, sides.Bottom, sides.Left);
}
