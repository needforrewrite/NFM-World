using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace TightPack.Generator;

/// <summary>Turns the members of a <c>GenerateType.Compact</c> type into <see cref="CompactNode"/>s.</summary>
internal sealed class CompactParser(
    INamedTypeSymbol root,
    TypeModel model,
    Compilation compilation,
    CancellationToken cancellationToken
)
{
    /// <summary>
    /// The structs being flattened. A struct can only contain itself through a collection, and that
    /// inner one has to call its own generated code or the expansion would not end.
    /// </summary>
    private readonly HashSet<ISymbol> _open = new(SymbolEqualityComparer.Default) { root };

    /// <summary>Returns null when the type cannot be serialized.</summary>
    public CompactNode? Build(ITypeSymbol type, ISymbol? owner, bool fixedWidth = false, bool isElement = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (owner is not null)
        {
            if (TypeParser.TryGetCustomFormatter(owner, out _))
            {
                return Leaf(type, owner);
            }

            fixedWidth |= TypeParser.HasAttribute(owner, "TightPackFixedWidthAttribute");
        }

        var node = new CompactNode { TypeName = TypeParser.FullName(type), FixedWidth = fixedWidth };

        if (type.SpecialType == SpecialType.System_Boolean)
        {
            node.Kind = CompactKind.Boolean;

            return node;
        }

        if (type.SpecialType == SpecialType.System_String)
        {
            node.Kind = CompactKind.String;

            return node;
        }

        ITypeSymbol scalar = type;

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
        {
            scalar = underlying;
            node.EnumUnderlying = TypeParser.FullName(underlying);
        }

        if (TypeParser.TryGetScalarMethod(scalar, out string method))
        {
            node.Kind = CompactKind.Scalar;
            node.Method = method;

            return node;
        }

        if (type is IArrayTypeSymbol { Rank: 1 } array)
        {
            return Sequence(node, array.ElementType, owner, isArray: true) ?? Leaf(type, owner);
        }

        if (type is not INamedTypeSymbol named)
        {
            return Leaf(type, owner);
        }

        if (named.IsTupleType && named.TupleElements.Length >= 2)
        {
            node.Kind = CompactKind.Tuple;

            for (int i = 0; i < named.TupleElements.Length; i++)
            {
                if (Build(named.TupleElements[i].Type, null, fixedWidth) is not { } element)
                {
                    return null;
                }

                node.Children.Add(($"Item{i + 1}", element));
            }

            return node;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            if (Build(named.TypeArguments[0], null, fixedWidth) is not { } value)
            {
                return null;
            }

            node.Kind = CompactKind.Nullable;
            node.Children.Add(("", value));

            return node;
        }

        if (TypeParser.MetaName(named.OriginalDefinition) == "System.Collections.Generic.List<T>")
        {
            return Sequence(node, named.TypeArguments[0], owner, isArray: false) ?? Leaf(type, owner);
        }

        return Flatten(node, named, fixedWidth, isElement) ?? Leaf(type, owner);
    }

    private CompactNode? Sequence(CompactNode node, ITypeSymbol elementType, ISymbol? owner, bool isArray)
    {
        if (Build(elementType, null, node.FixedWidth, isElement: true) is not { } element)
        {
            return null;
        }

        node.Kind = CompactKind.Sequence;
        node.IsArray = isArray;
        node.Children.Add(("", element));
        node.Delta = owner is not null
                     && TypeParser.HasAttribute(owner, "TightPackDeltaAttribute")
                     && element is
                     {
                         Kind: CompactKind.Scalar,
                         EnumUnderlying: null,
                         Method: "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64",
                     };

        return node;
    }

    private CompactNode? Flatten(CompactNode node, INamedTypeSymbol type, bool fixedWidth, bool isElement)
    {
        if (!type.IsValueType || !compilation.IsSymbolAccessibleWithin(type, root) || !_open.Add(type))
        {
            return null;
        }

        try
        {
            node.Kind = CompactKind.Struct;

            return TypeParser.IsPackable(type, compilation)
                ? FlattenPackable(node, type, fixedWidth, isElement)
                : FlattenPlain(node, type, fixedWidth);
        }
        finally
        {
            _open.Remove(type);
        }
    }

    /// <summary>
    /// Flattens a <c>[TightPackable]</c> struct through the members it declares. It has to be possible
    /// to read and rebuild it from here, and it must not be written in a format of its own choosing.
    /// </summary>
    private CompactNode? FlattenPackable(CompactNode node, INamedTypeSymbol type, bool fixedWidth, bool isElement)
    {
        // Metadata omits members this compilation cannot see, so a foreign struct could lose some.
        if (!SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, root.ContainingAssembly)
            || !TypeParser.HasAttribute(type, "TightPackableAttribute"))
        {
            return null;
        }

        TypeModel? nested = TypeParser.Parse(type, compilation, new DiagnosticSink(), cancellationToken, membersOnly: true);

        if (nested is null
            || nested.Kind is not (GenerateKind.Object or GenerateKind.Compact)
            || nested.HasSerializationCallbacks
            || !CanRebuild(type, nested))
        {
            return null;
        }

        // An element is a record of its own, which is exactly what a compact struct writes for itself.
        if (isElement && nested.Kind == GenerateKind.Compact)
        {
            return null;
        }

        node.Struct = nested;

        foreach (MemberModel member in nested.Members)
        {
            if (Build(member.Type!, member.Symbol, fixedWidth) is not { } child)
            {
                return null;
            }

            node.Children.Add((member.Name, child));
        }

        return node;
    }

    private bool CanRebuild(INamedTypeSymbol type, TypeModel nested)
    {
        foreach (MemberModel member in nested.Members)
        {
            if (!compilation.IsSymbolAccessibleWithin(member.Symbol!, root))
            {
                return false;
            }

            if (member.Symbol is IPropertySymbol property
                && (property.GetMethod is not { } getter
                    || !compilation.IsSymbolAccessibleWithin(getter, root)
                    || (property.SetMethod is { } setter && !compilation.IsSymbolAccessibleWithin(setter, root))))
            {
                return false;
            }
        }

        return nested.Ctor is not { } ctor
               || type.InstanceConstructors.Any(c =>
                   compilation.IsSymbolAccessibleWithin(c, root)
                   && c.Parameters.Select(p => TypeParser.FullName(p.Type)).SequenceEqual(ctor.ParameterTypes)
               );
    }

    /// <summary>
    /// Flattens an unmanaged struct that is nothing but public fields, such as <c>Vector3</c>. Copying
    /// those fields copies the value, so it needs no attribute and no formatter.
    /// </summary>
    private CompactNode? FlattenPlain(CompactNode node, INamedTypeSymbol type, bool fixedWidth)
    {
        if (!type.IsUnmanagedType
            || type.GetAttributes().Any(a => a.AttributeClass?.Name == "InlineArrayAttribute"))
        {
            return null;
        }

        foreach (IFieldSymbol field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst)
            {
                continue;
            }

            if (field.DeclaredAccessibility != Accessibility.Public
                || field.IsReadOnly
                || field.IsFixedSizeBuffer
                || Build(field.Type, field, fixedWidth) is not { } child)
            {
                return null;
            }

            node.Children.Add((field.Name, child));
        }

        return node.Children.Count == 0 ? null : node;
    }

    private CompactNode? Leaf(ITypeSymbol type, ISymbol? owner)
    {
        var leaf = new MemberModel { Name = owner?.Name ?? "", TypeName = TypeParser.FullName(type) };

        if (owner is not null && TypeParser.TryGetCustomFormatter(owner, out INamedTypeSymbol? formatter))
        {
            leaf.WriteKind = MemberWriteKind.Formatter;
            leaf.FormatterExpression = TypeParser.InstantiateFormatter(formatter!);
            leaf.IsCustomFormatter = true;
        }
        else if (!TypeParser.Classify(type, leaf, compilation, owner))
        {
            return null;
        }
        else if (leaf.WriteKind == MemberWriteKind.Formatter)
        {
            TypeParser.AddDependentFormatters(model, type, compilation);
        }

        model.CompactLeaves.Add(leaf);

        return new CompactNode
        {
            Kind = CompactKind.Leaf,
            TypeName = leaf.TypeName,
            Leaf = leaf,
            HasNullFlag = type.IsReferenceType,
        };
    }
}
