using System.Collections.Generic;
using System.Linq;

namespace TightPack.Generator;

/// <summary>
/// Emits <c>GenerateType.Compact</c>. A type is one record: a bitset holding its bools and what is
/// absent or zero, then the remaining values in order. Tuples and structs share their record's bitset;
/// each composite element of a sequence is a record of its own.
/// </summary>
internal static partial class Emitter
{
    /// <summary>Matches <c>TightPackCompact.FlagsPerWord</c>.</summary>
    private const int FlagsPerWord = 56;

    private const string CompactHelpers = "global::TightPack.TightPackCompact";
    private const string Exceptions = "global::TightPack.TightPackSerializationException";

    private static void EmitCompact(CodeWriter w, TypeModel model)
    {
        List<CompactNode> roots = model.Members.ConvertAll(m => m.Compact!);

        // A class spends the first flag on not being null.
        int reserved = model.IsValueType ? 0 : 1;

        BeginSerialize(w, model);

        if (!model.IsValueType)
        {
            w.Open("if (value is null)");
            w.Line("writer.WriteCompactUInt64(0UL);");
            w.Line("return;");
            w.Close();
            w.Blank();
        }

        EmitCallbacks(w, model.OnSerializing, "value");
        new CompactRecord(w, "", roots, reserved).Write(i => $"value.{model.Members[i].Name}");
        EmitCallbacks(w, model.OnSerialized, "value");
        w.Close();
        w.Blank();

        BeginDeserialize(w, model);
        var record = new CompactRecord(w, "", roots, reserved);

        if (!model.IsValueType)
        {
            // A null is a single zero, however many words the flags would take.
            record.ReadFlagWord(0);
            w.Open("if (__b0 == 0UL)");
            w.Line("value = default;");
            w.Line("return;");
            w.Close();
            w.Blank();
            w.Open("if ((__b0 & 1UL) == 0UL)");
            w.Line($"{Exceptions}.ThrowInvalidFlags(typeof({model.TypeName}));");
            w.Close();
            w.Blank();
        }

        record.ReadFlags(from: reserved);

        bool inPlace = UsesInPlace(model);

        if (inPlace)
        {
            w.Line($"value = new {model.TypeName}();");
            EmitCallbacks(w, model.OnDeserializing, "value");
        }

        for (int i = 0; i < roots.Count; i++)
        {
            w.Line($"{model.Members[i].TypeName} __m{i} = default;");
            record.Read($"__m{i}", roots[i]);
            EmitNullChecks(w, model, $"__m{i}", model.Members[i]);
        }

        if (inPlace)
        {
            for (int i = 0; i < roots.Count; i++)
            {
                w.Line($"value.{model.Members[i].Name} = __m{i};");
            }
        }
        else
        {
            EmitAssign(w, model, "value", i => $"__m{i}");
        }

        EmitCallbacks(w, model.OnDeserialized, "value");
        w.Close();
    }

    /// <summary>One bitset and the values it describes.</summary>
    private sealed class CompactRecord
    {
        private readonly CodeWriter _w;

        /// <summary>Keeps the locals of nested records apart; C# does not allow shadowing them.</summary>
        private readonly string _prefix;

        private readonly List<CompactNode> _roots;
        private readonly int _reserved;
        private readonly int _flagCount;
        private readonly int _wordCount;
        private int _locals;

        public CompactRecord(CodeWriter w, string prefix, List<CompactNode> roots, int reserved)
        {
            _w = w;
            _prefix = prefix;
            _roots = roots;
            _reserved = reserved;
            _flagCount = reserved;

            foreach (CompactNode root in roots)
            {
                _flagCount = AssignFlags(root, _flagCount);
            }

            // A record must take at least a byte, because a reader bounds element counts by it.
            _wordCount = _flagCount == 0
                ? roots.Exists(r => r.AlwaysHasPayload) ? 0 : 1
                : (_flagCount + FlagsPerWord - 1) / FlagsPerWord;
        }

        private static int AssignFlags(CompactNode node, int next)
        {
            node.Flag = next;
            next += node.FlagCount;

            // The elements of a sequence are not part of this record.
            if (node.Kind != CompactKind.Sequence)
            {
                foreach ((_, CompactNode child) in node.Children)
                {
                    next = AssignFlags(child, next);
                }
            }

            return next;
        }

        private string NewLocal() => $"__{_prefix}v{_locals++}";

        private string Word(int index) => $"__{_prefix}b{index}";

        private string Test(int flag) => $"({Word(flag / FlagsPerWord)} & {1UL << (flag % FlagsPerWord)}UL) != 0UL";

        // ----- write -----

        public void Write(System.Func<int, string> access)
        {
            var conditions = new List<string>();

            if (_reserved != 0)
            {
                conditions.Add("true");
            }

            for (int i = 0; i < _roots.Count; i++)
            {
                Prepare(access(i), _roots[i], conditions);
            }

            for (int word = 0; word < _wordCount; word++)
            {
                IEnumerable<string> bits = conditions
                    .Skip(word * FlagsPerWord)
                    .Take(FlagsPerWord)
                    .Select(
                        (condition, bit) => condition == "true" ? $"{1UL << bit}UL" : $"(({condition}) ? {1UL << bit}UL : 0UL)"
                    );
                string value = string.Join(" | ", bits);
                _w.Line($"ulong {Word(word)} = {(value.Length == 0 ? "0UL" : value)};");
                _w.Line($"writer.WriteCompactUInt64({Word(word)});");
            }

            foreach (CompactNode root in _roots)
            {
                WritePayload(root);
            }
        }

        /// <summary>Copies the values into locals and collects the condition behind each flag, in flag order.</summary>
        private void Prepare(string expression, CompactNode node, List<string> conditions)
        {
            node.Local = NewLocal();
            _w.Line($"{node.TypeName} {node.Local} = {expression};");

            switch (node.Kind)
            {
                case CompactKind.Boolean:
                    conditions.Add(node.Local);

                    break;
                case CompactKind.Scalar when node.FlagCount != 0:
                    conditions.Add($"{CompactHelpers}.IsSet({ScalarValue(node, node.Local)})");

                    if (node.IsFloat)
                    {
                        conditions.Add($"{CompactHelpers}.IsSet({node.Local}) && {CompactHelpers}.IsShort({node.Local})");
                    }

                    break;
                case CompactKind.Leaf when node.HasNullFlag:
                    conditions.Add($"{node.Local} is not null");

                    break;
                case CompactKind.Nullable:
                    // The children of a null are read from a default value, so their flags are clear.
                    conditions.Add($"{node.Local}.HasValue");
                    Prepare($"{node.Local}.GetValueOrDefault()", node.Children[0].Node, conditions);

                    break;
                case CompactKind.Tuple or CompactKind.Struct:

                    foreach ((string name, CompactNode child) in node.Children)
                    {
                        Prepare($"{node.Local}.{name}", child, conditions);
                    }

                    break;
            }
        }

        private void WritePayload(CompactNode node)
        {
            switch (node.Kind)
            {
                case CompactKind.Boolean:

                    break;
                case CompactKind.Scalar when node.IsFloat:
                    _w.Open($"if ({Test(node.Flag + 1)})");
                    _w.Line($"writer.WriteCompact{node.Method}({node.Local});");
                    _w.Close();
                    _w.Open($"else if ({Test(node.Flag)})");
                    _w.Line($"writer.Write{node.Method}({node.Local});");
                    _w.Close();

                    break;
                case CompactKind.Nullable:
                    _w.Open($"if ({Test(node.Flag)})");
                    WritePayload(node.Children[0].Node);
                    _w.Close();

                    break;
                case CompactKind.Tuple or CompactKind.Struct:

                    foreach ((_, CompactNode child) in node.Children)
                    {
                        WritePayload(child);
                    }

                    break;
                case CompactKind.Sequence:
                    WriteSequence(node);

                    break;
                case var _ when node.FlagCount != 0:
                    _w.Open($"if ({Test(node.Flag)})");
                    WriteSingleValue(node, node.Local);
                    _w.Close();

                    break;
                default:
                    WriteSingleValue(node, node.Local);

                    break;
            }
        }

        private void WriteSequence(CompactNode node)
        {
            CompactNode element = node.Children[0].Node;

            if (element.Kind == CompactKind.Boolean)
            {
                _w.Line($"writer.WriteCompactBooleans({node.Local});");

                return;
            }

            if (node.IsArray && element is { Method: "Byte", EnumUnderlying: null })
            {
                _w.Line($"writer.WriteCompactBytes({node.Local});");

                return;
            }

            string count = $"{node.Local}.{(node.IsArray ? "Length" : "Count")}";
            string index = $"{node.Local}_i";
            string previous = $"{node.Local}_p";
            _w.Line($"writer.WriteCompactLength({node.Local} is null ? -1 : {count});");
            _w.Open($"if ({node.Local} is not null)");

            if (node.Delta)
            {
                _w.Line($"long {previous} = 0L;");
            }

            _w.Open($"for (int {index} = 0; {index} < {count}; {index}++)");

            if (node.Delta)
            {
                _w.Line($"writer.WriteCompactDelta(unchecked((long){node.Local}[{index}]), ref {previous});");
            }
            else if (IsRecord(element))
            {
                ElementRecord(node, element).Write(_ => $"{node.Local}[{index}]");
            }
            else
            {
                string item = $"{node.Local}_e";
                _w.Line($"{element.TypeName} {item} = {node.Local}[{index}];");
                WriteElement(element, item);
            }

            _w.Close();
            _w.Close();
        }

        private void WriteElement(CompactNode element, string item)
        {
            if (element.Kind == CompactKind.Sequence)
            {
                // Sequences carry no flags, so one inside another needs no record.
                element.Local = item;
                WriteSequence(element);
            }
            else
            {
                WriteSingleValue(element, item);
            }
        }

        private void WriteSingleValue(CompactNode node, string value)
        {
            switch (node.Kind)
            {
                case CompactKind.String:
                    _w.Line($"writer.WriteCompactString({value});");

                    break;
                case CompactKind.Scalar:
                    _w.Line($"writer.Write{ScalarMethod(node)}({ScalarValue(node, value)});");

                    break;
                default:
                    EmitValueWrite(_w, "writer", value, node.Leaf!);

                    break;
            }
        }

        // ----- read -----

        public void ReadFlags(int from = 0)
        {
            for (int word = from; word < _wordCount; word++)
            {
                ReadFlagWord(word);
            }
        }

        public void ReadFlagWord(int word)
        {
            int used = System.Math.Min(_flagCount - word * FlagsPerWord, FlagsPerWord);
            _w.Line($"ulong {Word(word)} = reader.ReadCompactFlags({used});");
        }

        /// <summary>Reads into <paramref name="target"/>, a local that already holds the default value.</summary>
        public void Read(string target, CompactNode node)
        {
            switch (node.Kind)
            {
                case CompactKind.Boolean:
                    _w.Line($"{target} = {Test(node.Flag)};");

                    break;
                case CompactKind.Scalar when node.IsFloat:
                    _w.Open($"if ({Test(node.Flag)})");
                    _w
                        .Line(
                            $"{target} = {Test(node.Flag + 1)} ? reader.ReadCompact{node.Method}() : reader.Read{node.Method}();"
                        );
                    _w.Close();

                    break;
                case CompactKind.Nullable:
                    CompactNode value = node.Children[0].Node;
                    string inner = NewLocal();
                    _w.Open($"if ({Test(node.Flag)})");
                    _w.Line($"{value.TypeName} {inner} = default;");
                    Read(inner, value);
                    _w.Line($"{target} = {inner};");
                    _w.Close();

                    break;
                case CompactKind.Tuple or CompactKind.Struct:
                    ReadComposite(target, node);

                    break;
                case CompactKind.Sequence:
                    ReadSequence(target, node);

                    break;
                case var _ when node.FlagCount != 0:
                    _w.Open($"if ({Test(node.Flag)})");
                    ReadSingleValue(target, node);
                    _w.Close();

                    break;
                default:
                    ReadSingleValue(target, node);

                    break;
            }
        }

        private void ReadComposite(string target, CompactNode node)
        {
            var locals = new List<string>();

            for (int i = 0; i < node.Children.Count; i++)
            {
                CompactNode child = node.Children[i].Node;
                string local = NewLocal();
                locals.Add(local);
                _w.Line($"{child.TypeName} {local} = default;");
                Read(local, child);

                if (node.Struct is not null)
                {
                    EmitNullChecks(_w, node.Struct, local, node.Struct.Members[i]);
                }
            }

            if (node.Kind == CompactKind.Tuple)
            {
                _w.Line($"{target} = ({string.Join(", ", locals)});");
            }
            else if (node.Struct is not null)
            {
                EmitAssign(_w, node.Struct, target, i => locals[i]);
            }
            else
            {
                IEnumerable<string> fields = node.Children.Select((c, i) => $"{c.Name} = {locals[i]}");
                _w.Line($"{target} = new {node.TypeName} {{ {string.Join(", ", fields)} }};");
            }
        }

        private void ReadSequence(string target, CompactNode node)
        {
            CompactNode element = node.Children[0].Node;

            if (element.Kind == CompactKind.Boolean)
            {
                _w.Line($"{target} = reader.ReadCompactBoolean{(node.IsArray ? "Array" : "List")}();");

                return;
            }

            if (node.IsArray && element is { Method: "Byte", EnumUnderlying: null })
            {
                _w.Line($"{target} = reader.ReadCompactBytes();");

                return;
            }

            string name = NewLocal();
            string item = $"{name}_e";
            _w.Open($"if (reader.TryReadCompactLength(out int {name}_n))");
            _w.Line(
                node.IsArray
                    ? $"{node.TypeName} {name} = {NewArray(element.TypeName, $"{name}_n")};"
                    : $"{node.TypeName} {name} = new {node.TypeName}({name}_n);"
            );

            if (node.Delta)
            {
                _w.Line($"long {name}_p = 0L;");
            }

            _w.Open($"for (int {name}_i = 0; {name}_i < {name}_n; {name}_i++)");
            _w.Line($"{element.TypeName} {item} = default;");

            if (node.Delta)
            {
                _w.Line($"{item} = reader.ReadCompactDelta{element.Method}(ref {name}_p);");
            }
            else if (IsRecord(element))
            {
                CompactRecord record = ElementRecord(node, element, name);
                record.ReadFlags();
                record.Read(item, element);
            }
            else if (element.Kind == CompactKind.Sequence)
            {
                ReadSequence(item, element);
            }
            else
            {
                ReadSingleValue(item, element);
            }

            _w.Line(node.IsArray ? $"{name}[{name}_i] = {item};" : $"{name}.Add({item});");
            _w.Close();
            _w.Line($"{target} = {name};");
            _w.Close();
        }

        private void ReadSingleValue(string target, CompactNode node)
        {
            switch (node.Kind)
            {
                case CompactKind.String:
                    _w.Line($"{target} = reader.ReadCompactString();");

                    break;
                case CompactKind.Scalar:
                    string cast = node.EnumUnderlying is null ? "" : $"({node.TypeName})";
                    _w.Line($"{target} = {cast}reader.Read{ScalarMethod(node)}();");

                    break;
                default:
                    EmitValueRead(_w, target, node.Leaf!);

                    break;
            }
        }

        // ----- shared -----

        private static bool IsRecord(CompactNode node) =>
            node.Kind is CompactKind.Tuple or CompactKind.Struct or CompactKind.Nullable;

        private CompactRecord ElementRecord(CompactNode sequence, CompactNode element, string? name = null) =>
            new(_w, (name ?? sequence.Local).TrimStart('_') + "_", new List<CompactNode> { element }, 0);

        private static string ScalarValue(CompactNode node, string value) =>
            node.EnumUnderlying is null ? value : $"unchecked(({node.EnumUnderlying}){value})";

        private static string ScalarMethod(CompactNode node) =>
            node.Method is "Decimal"
            || (!node.FixedWidth
                && node.Method is "Char" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64"
                    or "TimeSpan" or "DateOnly" or "TimeOnly" or "Rune")
                ? "Compact" + node.Method
                : node.Method;

        /// <summary>The length of a jagged array goes into the first pair of brackets, not the last.</summary>
        private static string NewArray(string elementType, string length)
        {
            int brackets = elementType.Length;

            while (brackets >= 2 && elementType[brackets - 1] == ']')
            {
                brackets = elementType.LastIndexOf('[', brackets - 1);
            }

            return $"new {elementType.Substring(0, brackets)}[{length}]{elementType.Substring(brackets)}";
        }
    }
}
