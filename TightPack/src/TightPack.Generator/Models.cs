using System.Collections.Generic;
using Microsoft.CodeAnalysis;

namespace TightPack.Generator;

internal enum GenerateKind
{
    Object,
    VersionTolerant,
    CircularReference,
    Collection,
    NoGenerate,
    Union,
    Compact,
}

internal enum MemberWriteKind
{
    /// <summary>A fixed-width primitive written with a dedicated writer method.</summary>
    Scalar,

    /// <summary>A primitive-shaped value the writer writes through the enum methods.</summary>
    Enum,

    /// <summary>UTF-8 string with a length prefix.</summary>
    String,

    /// <summary>A generated <c>ITightPackable</c> type.</summary>
    Packable,

    /// <summary>Anything resolved through <c>TightPackFormatterProvider</c>.</summary>
    Formatter,

    /// <summary>A tuple whose elements are written individually; see <see cref="MemberModel.TupleElements"/>.</summary>
    Tuple,
}

internal sealed class MemberModel
{
    public string Name = "";

    /// <summary>Fully qualified type name, e.g. <c>global::System.Int32</c>.</summary>
    public string TypeName = "";

    public MemberWriteKind WriteKind;

    /// <summary>Writer/reader method suffix, e.g. <c>Int32</c> for <c>WriteInt32</c>.</summary>
    public string Method = "";

    /// <summary>
    /// For a <see cref="MemberWriteKind.Formatter"/> member, the expression that constructs its
    /// formatter, so generated code can hold the instance in a static field instead of looking it
    /// up per access. Null when no concrete formatter can be named.
    /// </summary>
    public string? FormatterExpression;

    /// <summary>The static field holding <see cref="FormatterExpression"/>, assigned by the emitter.</summary>
    public string? FormatterField;

    /// <summary>The formatter was chosen for this member alone, so it must not become the type's default.</summary>
    public bool IsCustomFormatter;

    public ISymbol? Symbol;
    public ITypeSymbol? Type;

    /// <summary>How the member is written in a <see cref="GenerateKind.Compact"/> type.</summary>
    public CompactNode? Compact;

    public int Order = -1;

    /// <summary>True when the member is assignable from an object initializer (set or init).</summary>
    public bool CanAssign;

    /// <summary>True when the member is assignable outside an initializer (field or <c>set</c>).</summary>
    public bool CanAssignDirect;

    /// <summary>True for a field, false for a property.</summary>
    public bool IsField;

    /// <summary>
    /// The member is <c>required</c>, so the value has to be built through an object initializer:
    /// a parameterless constructor followed by assignments does not compile.
    /// </summary>
    public bool IsRequired;

    /// <summary>
    /// For a tuple member, its elements in order: the emitter writes them individually, which
    /// reaches a scalar writer directly instead of a provider lookup and a virtual call per element.
    /// Null for every other member.
    /// </summary>
    public List<MemberModel>? TupleElements;

    /// <summary>
    /// Suffixes that lead from the member to each value null checks cover: empty for the member
    /// itself, <c>.Item1</c> for a tuple element. Empty when null checks are off.
    /// </summary>
    public readonly List<string> NonNullPaths = [];
}

internal sealed class CtorModel
{
    /// <summary>Constructor parameter type names, in declaration order.</summary>
    public readonly List<string> ParameterTypes = [];

    /// <summary>Member index bound to each parameter, or -1.</summary>
    public readonly List<int> ParameterMembers = [];
}

internal sealed class TypeModel
{
    public string HintName = "";
    public string TypeName = "";

    /// <summary>The declared name without type parameters, used to name the static constructor.</summary>
    public string SimpleName = "";

    public string Namespace = "";

    /// <summary>Enclosing type declarations, outermost first, each already fully qualified.</summary>
    public List<string> Containers = [];

    public GenerateKind Kind;
    public bool IsValueType;

    /// <summary>The assembly declares <c>[TightPackNullChecks]</c>.</summary>
    public bool NullChecks;

    /// <summary>The partial declaration to emit, e.g. <c>readonly partial struct Foo</c>.</summary>
    public string Declaration = "";

    /// <summary>
    /// A type parameter member is written through the formatter provider; the generated member
    /// declares the generic constraint, so <c>T</c> is legal there but not in a static method.
    /// </summary>
    public bool HasTypeParameters;

    /// <summary>True when the type can be written as one raw memory block.</summary>
    public bool Blittable;

    public readonly List<MemberModel> Members = [];
    public CtorModel? Ctor;

    /// <summary>The values of a compact type that go through a formatter or other generated code.</summary>
    public readonly List<MemberModel> CompactLeaves = [];

    public int BlittableSize;

    /// <summary>Byte offsets of every <c>bool</c> in the blitted image, nested ones included.</summary>
    public List<int> BooleanOffsets = [];

    public readonly List<UnionCaseModel> UnionCases = [];

    /// <summary>
    /// Registrations this type emits for formatters its wrapper members look up at runtime, so those
    /// types need no reflection-built formatter of their own.
    /// </summary>
    public readonly List<string> DependentFormatters = [];

    public readonly List<string> OnSerializing = [];
    public readonly List<string> OnSerialized = [];
    public readonly List<string> OnDeserializing = [];
    public readonly List<string> OnDeserialized = [];

    public bool HasSerializationCallbacks =>
        OnSerializing.Count != 0
        || OnSerialized.Count != 0
        || OnDeserializing.Count != 0
        || OnDeserialized.Count != 0;
}

internal sealed class UnionCaseModel
{
    public ushort Tag;
    public string TypeName = "";
}
