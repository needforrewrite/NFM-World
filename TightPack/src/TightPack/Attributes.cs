namespace TightPack;

/// <summary>
/// Marks a type for generated <see cref="ITightPackable{T}"/> serialization.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited =
    false)]
public sealed class TightPackableAttribute : Attribute
{
    public GenerateType GenerateType { get; }
    public SerializeLayout SerializeLayout { get; }

    public TightPackableAttribute(GenerateType generateType = GenerateType.Object)
    {
        GenerateType = generateType;
        SerializeLayout = generateType is GenerateType.VersionTolerant or GenerateType.CircularReference
            ? SerializeLayout.Explicit
            : SerializeLayout.Sequential;
    }

    public TightPackableAttribute(SerializeLayout serializeLayout)
    {
        GenerateType = GenerateType.Object;
        SerializeLayout = serializeLayout;
    }

    public TightPackableAttribute(GenerateType generateType, SerializeLayout serializeLayout)
    {
        GenerateType = generateType;
        SerializeLayout = serializeLayout;
    }
}

/// <summary>
/// Makes the <see cref="TightPackableAttribute">TightPackable</see> types declared in this assembly
/// throw on a null their declaration does not allow, instead of deserializing an invalid value.
/// </summary>
/// <remarks>
/// A null struct payload throws, as does a null in a member (or tuple element of one) whose reference
/// type is not annotated nullable. That includes a member an older version tolerant payload lacks, so
/// declare members added later as nullable. Members in a <c>#nullable disable</c> context are not
/// checked, and neither are the elements of a collection member. The wire format does not change.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TightPackNullChecksAttribute : Attribute;

/// <summary>
/// Stops the structs declared in this assembly from being blitted when they contain a
/// <see cref="DateOnly"/>, <see cref="TimeOnly"/> or <see cref="System.Text.Rune"/>, at any depth. A
/// raw image can hold bits that are no valid value of those types; written member by member, they are
/// rebuilt through constructors that reject them. A struct with a <see cref="decimal"/> is never blitted.
/// </summary>
/// <remarks>
/// This changes the wire format of the affected structs, so both sides have to agree on it and stored
/// data has to be written again. A struct that is no longer blitted also needs settable members or a
/// matching constructor. An invalid value throws <see cref="ArgumentOutOfRangeException"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TightPackStrictBlittingAttribute : Attribute;

public enum GenerateType
{
    /// <summary>Fixed member order; a member count header catches schema drift.</summary>
    Object,

    /// <summary>Append-only member evolution; the reader skips members it does not know.</summary>
    VersionTolerant,

    /// <summary>Version tolerant, with object identity preserved (cycles allowed).</summary>
    CircularReference,

    /// <summary>The type itself is a collection; a formatter is generated for it.</summary>
    Collection,

    /// <summary>Do not generate anything (a hand-written formatter exists).</summary>
    NoGenerate,

    /// <summary>Abstract class or interface dispatching to tagged implementations.</summary>
    Union,

    /// <summary>
    /// Trades the fixed-width layout for size. Bools, nulls and zeroes take one bit each in a shared
    /// bitset, integers are varints, and tuples and simple structs are flattened into the type that
    /// holds them. Payloads carry no member count, so changing the members breaks old ones.
    /// </summary>
    Compact,
}

public enum SerializeLayout
{
    /// <summary>Members are written in declaration (or order-attribute) order.</summary>
    Sequential,

    /// <summary>Members carry their own length so a reader can skip unknown ones.</summary>
    Explicit,
}

/// <summary>
/// Dispatches an abstract class or interface to a tagged implementation. Every derived type
/// listed here must be <see cref="TightPackableAttribute">TightPackable</see> and a reference type.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface, AllowMultiple = true, Inherited = false)]
public sealed class TightPackUnionAttribute : Attribute
{
    public ushort Tag { get; }
    public Type Type { get; }

    public TightPackUnionAttribute(ushort tag, Type type)
    {
        Tag = tag;
        Type = type;
    }
}

/// <summary>Overrides the implicit (declaration) order of a member.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TightPackOrderAttribute : Attribute
{
    public int Order { get; }

    public TightPackOrderAttribute(int order)
    {
        Order = order;
    }
}

/// <summary>
/// In a <see cref="GenerateType.Compact"/> type, writes the integers of this member at full width. For
/// hashes and random ids, which a varint only makes longer.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TightPackFixedWidthAttribute : Attribute;

/// <summary>
/// In a <see cref="GenerateType.Compact"/> type, writes an array or list as the differences between
/// neighbours. For sorted or slowly changing values. The elements are integers, or tuples and structs
/// that can be flattened, whose members are then each compared with the previous element's.
/// </summary>
/// <remarks>
/// Order 1 expects an integer to stay as it was. Order 2 expects it to change by as much as it last did,
/// which suits anything that moves smoothly. Floats and enums are compared bit by bit at either order.
/// <para>
/// <see cref="Columns"/> is for data that is compressed afterwards. It stores each member's differences
/// together, split by byte, which a compressor finds far more in; on its own it is the larger layout.
/// Every value then has to be an integer that is not fixed-width, a float, an enum or a bool.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TightPackDeltaAttribute(int order = 1) : Attribute
{
    public int Order { get; } = order;

    public bool Columns { get; set; }
}

/// <summary>
/// Lets the <see cref="GenerateType.Compact"/> types of this assembly treat a type it does not own as
/// the integer inside it, for varints and deltas.
/// </summary>
/// <remarks>
/// <paramref name="member"/> names the field or property that yields the integer, and
/// <paramref name="factory"/> the static method that takes it and returns the type. The pair has to
/// round-trip every value. Changing this changes the wire format of the types it applies to.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class TightPackSurrogateAttribute(Type type, string member, string factory) : Attribute
{
    public Type Type { get; } = type;
    public string Member { get; } = member;
    public string Factory { get; } = factory;
}

/// <summary>Excludes a member that would otherwise be serialized.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TightPackIgnoreAttribute : Attribute;

/// <summary>Includes a non-public member that would otherwise be excluded.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TightPackIncludeAttribute : Attribute;

/// <summary>Selects the constructor used to rebuild the value. Required when there is more than one.</summary>
[AttributeUsage(AttributeTargets.Constructor, Inherited = false)]
public sealed class TightPackConstructorAttribute : Attribute;

/// <summary>
/// Allows a member whose type has no known formatter to be resolved through the provider at runtime.
/// Applied to the declaring type, it covers every member of that type — the escape hatch for types
/// built from members defined in assemblies that do not reference TightPack.
/// </summary>
[AttributeUsage(
    AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct,
    Inherited = false)]
public sealed class TightPackAllowSerializeAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TightPackOnSerializingAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TightPackOnSerializedAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TightPackOnDeserializingAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TightPackOnDeserializedAttribute : Attribute;

/// <summary>
/// Replaces the member's formatter. The formatter type must derive from
/// <see cref="TightPackFormatter{T}"/> for the member type, and is instantiated through its
/// static <c>Default</c> member when one exists, else through its parameterless constructor.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class TightPackCustomFormatterAttribute : Attribute
{
    public Type FormatterType { get; }

    public TightPackCustomFormatterAttribute(Type formatterType)
    {
        ArgumentNullException.ThrowIfNull(formatterType);
        FormatterType = formatterType;
    }
}
