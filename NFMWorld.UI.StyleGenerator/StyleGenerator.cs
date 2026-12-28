using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NFMWorld.UI.StyleGenerator;

/// <summary>
/// Writes everything about a <c>[Style]</c> struct that repeats its field list: <c>Resolved</c>,
/// <c>Over</c>, <c>Unset</c>, equality and the <c>Sx</c> factory method with its shorthands.
/// </summary>
[Generator]
public sealed class StyleGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor TooManyFields = new(
        "NFMWUI001",
        "Too many style fields",
        "{0} has more than 64 fields, which is all the unset mask can hold",
        "Style",
        DiagnosticSeverity.Error,
        true
    );

    private static readonly DiagnosticDescriptor UnknownField = new(
        "NFMWUI002",
        "Unknown style field",
        "Shorthand '{0}' names '{1}', which is not a field of {2}",
        "Style",
        DiagnosticSeverity.Error,
        true
    );

    private static readonly DiagnosticDescriptor NotOptional = new(
        "NFMWUI003",
        "Style field cannot be left out",
        "{0}.{1} must be nullable or a measurement with an Undefined value, or an overlay could not leave it alone",
        "Style",
        DiagnosticSeverity.Error,
        true
    );

    private sealed class Field(string name, string type, string valueType, bool nullable, bool isEnum, string? fallback)
    {
        public readonly string Name = name;
        public readonly string Type = type;
        public readonly string ValueType = valueType;
        public readonly bool Nullable = nullable;
        public readonly bool IsEnum = isEnum;
        public readonly string? Fallback = fallback;
        public string Parameter => char.ToLowerInvariant(Name[0]) + Name.Substring(1);
        public string IsSet(string owner) => Nullable ? $"{owner}{Name} is not null" : $"{owner}{Name}.Unit != Undefined";
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var sources = context.SyntaxProvider.ForAttributeWithMetadataName(
            "NFMWorld.Reactor.StyleAttribute",
            static (node, _) => node is StructDeclarationSyntax,
            static (syntax, _) => Generate((INamedTypeSymbol)syntax.TargetSymbol)
        );

        // The generated text and the diagnostics are compared by value, so an unrelated edit adds nothing.
        context.RegisterSourceOutput(
            sources.Select(static (result, _) => (result.Name, result.Source)),
            static (output, result) =>
            {
                if (result.Source is not null)
                    output.AddSource(result.Name + ".g.cs", result.Source);
            }
        );
        context.RegisterSourceOutput(
            sources,
            static (output, result) =>
            {
                foreach (var diagnostic in result.Diagnostics)
                    output.ReportDiagnostic(diagnostic);
            }
        );
    }

    private static (string Name, string? Source, ImmutableArray<Diagnostic> Diagnostics) Generate(INamedTypeSymbol type)
    {
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var fields = new List<Field>();

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsImplicitlyDeclared || field.DeclaredAccessibility != Accessibility.Public)
                continue;
            var nullable = field.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            var value = nullable ? ((INamedTypeSymbol)field.Type).TypeArguments[0] : field.Type;

            if (!nullable && value.GetMembers("Undefined").IsEmpty)
                diagnostics.Add(Diagnostic.Create(NotOptional, field.Locations[0], type.Name, field.Name));

            fields.Add(
                new Field(
                    field.Name,
                    field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    value.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    nullable,
                    value.TypeKind == TypeKind.Enum,
                    Attribute(field, "StyleDefaultAttribute")?.ConstructorArguments[0].Value as string
                )
            );
        }

        if (fields.Count > 64)
            diagnostics.Add(Diagnostic.Create(TooManyFields, type.Locations[0], type.Name));

        var shorthands = new List<(string Name, bool Sides, string[] Fields)>();

        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass?.Name != "StyleShorthandAttribute")
                continue;
            var name = (string)attribute.ConstructorArguments[0].Value!;
            var targets = attribute.ConstructorArguments[1].Values.Select(v => (string)v.Value!).ToArray();
            var sides = attribute.NamedArguments.Any(a => a.Key == "Sides" && a.Value.Value is true);
            shorthands.Add((name, sides, targets));
            foreach (var target in targets)
                if (fields.All(f => f.Name != target))
                    diagnostics.Add(Diagnostic.Create(UnknownField, type.Locations[0], name, target, type.Name));
        }

        return diagnostics.Count > 0
            ? (type.Name, null, diagnostics.ToImmutable())
            : (type.Name, Write(type, fields, shorthands), ImmutableArray<Diagnostic>.Empty);
    }

    private static AttributeData? Attribute(ISymbol symbol, string name)
        => symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == name);

    private static string Write(
        INamedTypeSymbol type,
        List<Field> fields,
        List<(string Name, bool Sides, string[] Fields)> shorthands
    )
    {
        var name = type.Name;
        var text = new StringBuilder();

        text.Append(
            $$"""
              // <auto-generated/>
              #nullable enable
              using System;
              using static Microsoft.UI.Reactor.Layout.YogaUnit;

              namespace {{type.ContainingNamespace.ToDisplayString()}}
              {
                  partial struct {{name}} : IEquatable<{{name}}>, global::NFMWorld.Reactor.Sx.IStyle<{{name}}>
                  {
                      /// <summary>The fields of this style, for <see cref="Unset"/>.</summary>
                      [Flags]
                      public enum Property : ulong
                      {

              """
        );

        for (var i = 0; i < fields.Count; i++)
            text.Append($"            {fields[i].Name} = 1UL << {i},\n");

        // Shorthands name their longhands as a group, unless a field already has that name.

        foreach (var shorthand in shorthands)
        {
            var group = char.ToUpperInvariant(shorthand.Name[0]) + shorthand.Name.Substring(1);
            if (fields.All(f => f.Name != group))
                text.Append($"            {group} = {string.Join(" | ", shorthand.Fields)},\n");
        }

        text.Append(
            $$"""
                      }

                      private Property _unset;

                      /// <summary>
                      /// This style without <paramref name="properties"/>. Used as an overlay in <see cref="Over"/>, it
                      /// also removes them from the style below, which leaving a field null does not.
                      /// </summary>
                      public readonly {{name}} Unset(Property properties)
                      {
                          var result = this;

              """
        );
        foreach (var field in fields)
            text.Append(
                $"            if ((properties & Property.{field.Name}) != 0)\n                result.{field.Name} = {(field.Nullable ? "null" : field.ValueType + ".Undefined")};\n"
            );
        text.Append(
            $$"""
                          result._unset |= properties;

                          return result;
                      }

                      private readonly Property SetProperties()
                      {
                          Property set = 0;

              """
        );
        foreach (var field in fields)
            text.Append($"            if ({field.IsSet("")})\n                set |= Property.{field.Name};\n");
        text.Append(
            $$"""

                          return set;
                      }

                      /// <summary>
                      /// This style with <paramref name="overlay"/>'s set fields applied on top, minus what the overlay unset.
                      /// </summary>
                      public readonly {{name}} Over({{name}} overlay)
                      {
                          var below = overlay._unset == 0 ? this : Unset(overlay._unset);
                          var result = new {{name}}
                          {

              """
        );
        foreach (var field in fields)
            text.Append(
                field.Nullable
                    ? $"                {field.Name} = overlay.{field.Name} ?? below.{field.Name},\n"
                    : $"                {field.Name} = {field.IsSet("overlay.")} ? overlay.{field.Name} : below.{field.Name},\n"
            );
        text.Append(
            $$"""
                          };
                          // Still an overlay itself, so what either side removed stays removed unless it was set again.
                          var unset = overlay._unset | _unset;
                          if (unset != 0)
                              result._unset = unset & ~result.SetProperties();

                          return result;
                      }

                      /// <summary>This style with its default in every field it leaves out.</summary>
                      public readonly {{name}} Resolved
                      {
                          get
                          {
                              var result = this;

              """
        );
        foreach (var field in fields.Where(f => f.Fallback is not null))
            text.Append($"                result.{field.Name} ??= {field.Fallback};\n");
        text.Append(
            $$"""

                              return result;
                          }
                      }

                      public readonly bool Equals({{name}} other) => _unset == other._unset

              """
        );
        foreach (var field in fields)
            text.Append(
                "            && "
                + (field.IsEnum ? $"{field.Name} == other.{field.Name}"
                    : field.Nullable ? $"Nullable.Equals({field.Name}, other.{field.Name})"
                    : $"{field.Name}.Equals(other.{field.Name})")
                + "\n"
            );
        text.Append(
            $$"""
                      ;

                      public override readonly bool Equals(object? obj) => obj is {{name}} other && Equals(other);

                      public override readonly int GetHashCode()
                      {
                          var hash = new HashCode();
                          hash.Add((ulong)_unset);

              """
        );
        foreach (var field in fields)
            text.Append($"            hash.Add({field.Name});\n");
        text.Append(
            $$"""

                          return hash.ToHashCode();
                      }

                      public static bool operator ==({{name}} left, {{name}} right) => left.Equals(right);

                      public static bool operator !=({{name}} left, {{name}} right) => !left.Equals(right);
                  }
              }

              namespace NFMWorld.Reactor.Sx
              {
                  static partial class Sx
                  {
                      /// <summary>
                      /// Builds a <see cref="{{type.ToDisplayString()}}"/> from the named properties; the rest stay unset.
                      /// A single property wins over the shorthand that covers it.
                      /// </summary>
                      public static {{type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}} {{name}}(

              """
        );
        var parameters = fields.Select(f => $"            {f.ValueType}? {f.Parameter} = null").Concat(
            shorthands.Select(s => s.Sides
                ? $"            global::NFMWorld.Reactor.Sides? {s.Name} = null"
                : $"            {fields.First(f => f.Name == s.Fields[0]).ValueType}? {s.Name} = null"
            )
        );
        text.Append(string.Join(",\n", parameters));
        text.Append("\n        ) => new()\n        {\n");

        foreach (var field in fields)
        {
            var value = field.Parameter;
            var shorthand = shorthands.FirstOrDefault(s => s.Fields.Contains(field.Name));

            if (shorthand.Name is not null)
                value += shorthand.Sides
                    ? $" ?? ({field.ValueType}?){shorthand.Name}?.{SideNames[Array.IndexOf(shorthand.Fields, field.Name)]}"
                    : $" ?? {shorthand.Name}";
            if (!field.Nullable)
                value += $" ?? {field.ValueType}.Undefined";
            text.Append($"            {field.Name} = {value},\n");
        }

        text.Append("        };\n    }\n}\n");

        return text.ToString();
    }

    private static readonly string[] SideNames = ["Top", "Right", "Bottom", "Left"];
}
