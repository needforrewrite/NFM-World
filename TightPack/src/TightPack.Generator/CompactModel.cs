using System.Collections.Generic;

namespace TightPack.Generator;

internal enum CompactKind
{
    /// <summary>Lives in the bitset only.</summary>
    Boolean,

    /// <summary>A fixed-size BCL value or an enum, left out when all its bits are zero.</summary>
    Scalar,

    String,

    /// <summary>Written by a formatter or by its own generated code.</summary>
    Leaf,

    Tuple,

    /// <summary>A struct whose members are written as if they were the containing type's own.</summary>
    Struct,

    Nullable,

    /// <summary>A one-dimensional array or a list.</summary>
    Sequence,
}

/// <summary>One value in a <c>GenerateType.Compact</c> payload, and how to reach what it is made of.</summary>
internal sealed class CompactNode
{
    public CompactKind Kind;
    public string TypeName = "";

    /// <summary>Writer/reader method suffix of a scalar, e.g. <c>Int32</c>.</summary>
    public string Method = "";

    /// <summary>The underlying type to cast to when the scalar is an enum.</summary>
    public string? EnumUnderlying;

    /// <summary>The scalar opted out of the varint.</summary>
    public bool FixedWidth;

    /// <summary>The leaf's own classification.</summary>
    public MemberModel? Leaf;

    /// <summary>The leaf is a reference type, so null takes a flag instead of a payload.</summary>
    public bool HasNullFlag;

    /// <summary>The members of a tuple or struct, or the single value of a nullable or sequence.</summary>
    public readonly List<(string Name, CompactNode Node)> Children = [];

    /// <summary>How to rebuild a struct. Null when assigning its public fields is enough.</summary>
    public TypeModel? Struct;

    public bool IsArray;

    /// <summary>Elements are written as differences from the previous one.</summary>
    public bool Delta;

    /// <summary>The node's first bit in its record's bitset, assigned by the emitter.</summary>
    public int Flag;

    /// <summary>The local holding the value while it is written, assigned by the emitter.</summary>
    public string Local = "";

    public bool IsFloat => Kind == CompactKind.Scalar && Method is "Single" or "Double";

    /// <summary>Bits this node itself takes, without its children.</summary>
    public int FlagCount => Kind switch
    {
        CompactKind.Boolean or CompactKind.Nullable => 1,

        // Neither has a cheap test that sees every bit, and neither is often zero.
        CompactKind.Scalar when Method is "DateTimeOffset" or "Half" => 0,

        // The second flag selects the short form.
        CompactKind.Scalar when IsFloat => 2,
        CompactKind.Scalar => 1,
        CompactKind.Leaf when HasNullFlag => 1,
        _ => 0,
    };

    /// <summary>True when the value writes at least a byte whatever it holds.</summary>
    public bool AlwaysHasPayload => Kind switch
    {
        CompactKind.String or CompactKind.Sequence => true,
        CompactKind.Scalar or CompactKind.Leaf => FlagCount == 0,
        CompactKind.Tuple or CompactKind.Struct => Children.Exists(c => c.Node.AlwaysHasPayload),
        _ => false,
    };
}
