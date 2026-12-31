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

        public CompactRecord(
            CodeWriter w,
            string prefix,
            List<CompactNode> roots,
            int reserved,
            string? previous = null,
            string? beforePrevious = null
        )
        {
            if (previous is not null)
            {
                AssignPrevious(roots[0], previous, beforePrevious);
            }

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

        private static void AssignPrevious(CompactNode node, string previous, string? beforePrevious)
        {
            node.Previous = previous;
            node.BeforePrevious = beforePrevious;

            if (node.Kind == CompactKind.Sequence)
            {
                return;
            }

            foreach ((string name, CompactNode child) in node.Children)
            {
                string access = node.Kind == CompactKind.Nullable ? ".GetValueOrDefault()" : "." + name;
                AssignPrevious(child, previous + access, beforePrevious is null ? null : beforePrevious + access);
            }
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
                    conditions.Add(node.IsRelative ? $"{node.Local} != {node.Previous}" : node.Local);

                    break;
                case CompactKind.Scalar when node.IsRelative:
                    PrepareRelative(node, conditions);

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

        /// <summary>
        /// Computes how a scalar differs from its prediction. A float or an enum is compared bit by bit
        /// with the previous one; an integer is subtracted from the line through the previous two.
        /// </summary>
        private void PrepareRelative(CompactNode node, List<string> conditions)
        {
            string difference = Difference(node.Local);

            if (node.IsFloat)
            {
                _w.Line($"{RawFloat(node)} {difference} = {CompactHelpers}.Xor({node.Local}, {node.Previous});");
                conditions.Add($"{difference} != 0");
                conditions.Add($"{difference} != 0 && {CompactHelpers}.IsShort({difference})");

                return;
            }

            _w.Line(
                node.EnumUnderlying is null
                    ? $"long {difference} = unchecked((long){ScalarValue(node, node.Local)} - {Prediction(node)});"
                    : $"ulong {difference} = unchecked((ulong){ScalarValue(node, node.Local)} ^ (ulong){ScalarValue(node, node.Previous!)});"
            );
            conditions.Add($"{difference} != 0");
        }

        private static string Difference(string local) => local + "_d";

        private static string RawFloat(CompactNode node) => node.Method == "Single" ? "uint" : "ulong";

        private static string Prediction(CompactNode node) => Prediction(
            $"(long){ScalarValue(node, node.Previous!)}",
            node.BeforePrevious is null ? null : $"(long){ScalarValue(node, node.BeforePrevious)}"
        );

        private static string Prediction(string previous, string? beforePrevious) =>
            beforePrevious is null
                ? previous
                : $"{CompactHelpers}.Predict(unchecked({previous}), unchecked({beforePrevious}))";

        private void WritePayload(CompactNode node)
        {
            switch (node.Kind)
            {
                case CompactKind.Boolean:

                    break;
                case CompactKind.Scalar when node.IsRelative && node.IsFloat:
                    string raw = node.Method == "Single" ? "UInt32" : "UInt64";
                    _w.Open($"if ({Test(node.Flag + 1)})");
                    _w.Line($"writer.WriteCompact{raw}({Difference(node.Local)});");
                    _w.Close();
                    _w.Open($"else if ({Test(node.Flag)})");
                    _w.Line($"writer.Write{raw}({Difference(node.Local)});");
                    _w.Close();

                    break;
                case CompactKind.Scalar when node.IsRelative:
                    _w.Open($"if ({Test(node.Flag)})");
                    _w.Line(
                        $"writer.WriteCompact{(node.EnumUnderlying is null ? "Int64" : "UInt64")}({Difference(node.Local)});"
                    );
                    _w.Close();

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

            if (node.IsArray && element is { Method: "Byte", EnumUnderlying: null, Surrogate: null })
            {
                _w.Line($"writer.WriteCompactBytes({node.Local});");

                return;
            }

            string count = $"{node.Local}.{(node.IsArray ? "Length" : "Count")}";
            string index = $"{node.Local}_i";
            string previous = $"{node.Local}_p";
            string before = $"{node.Local}_q";
            string current = $"{node.Local}_e";
            _w.Line($"writer.WriteCompactLength({node.Local} is null ? -1 : {count});");
            _w.Open($"if ({node.Local} is not null)");

            string columns = $"{node.Local}_c";

            if (node.Columns)
            {
                int total = 0;
                AssignPrevious(element, previous, node.DeltaOrder == 2 ? before : null);
                AssignColumns(element, i => $"{columns}[{i} * {count} + {index}]", ref total);
                _w.Line($"ulong[] {columns} = new ulong[checked({total} * {count})];");
            }

            DeclarePrevious(node, element, previous, before);
            _w.Open($"for (int {index} = 0; {index} < {count}; {index}++)");

            if (node.Columns)
            {
                _w.Line($"{element.TypeName} {current} = {node.Local}[{index}];");
                WriteColumnValues(current, element);
                AdvancePrevious(node, index, current, previous, before);
            }
            else if (node.DeltaOrder != 0 && IsRecord(element))
            {
                _w.Line($"{element.TypeName} {current} = {node.Local}[{index}];");
                ElementRecord(node, element, previous, before).Write(_ => current);
                AdvancePrevious(node, index, current, previous, before);
            }
            else if (node.DeltaOrder != 0)
            {
                _w.Line($"long {current} = unchecked((long){ScalarValue(element, $"{node.Local}[{index}]")});");
                _w.Line(
                    $"writer.WriteCompactInt64(unchecked({current} - {Prediction(previous, node.DeltaOrder == 2 ? before : null)}));"
                );
                AdvancePrevious(node, index, current, previous, before);
            }
            else if (IsRecord(element))
            {
                ElementRecord(node, element).Write(_ => $"{node.Local}[{index}]");
            }
            else
            {
                _w.Line($"{element.TypeName} {current} = {node.Local}[{index}];");
                WriteElement(element, current);
            }

            _w.Close();

            if (node.Columns)
            {
                _w.Line($"writer.WriteCompactColumns({columns}, {count});");
            }

            _w.Close();
        }

        private static void AssignColumns(CompactNode node, System.Func<int, string> access, ref int next)
        {
            if (node.Kind is not (CompactKind.Tuple or CompactKind.Struct))
            {
                node.Column = access(next++);

                return;
            }

            foreach ((_, CompactNode child) in node.Children)
            {
                AssignColumns(child, access, ref next);
            }
        }

        private void WriteColumnValues(string value, CompactNode node)
        {
            if (node.Kind is CompactKind.Tuple or CompactKind.Struct)
            {
                foreach ((string name, CompactNode child) in node.Children)
                {
                    WriteColumnValues($"{value}.{name}", child);
                }

                return;
            }

            string difference = node switch
            {
                { Kind: CompactKind.Boolean } => $"{value} != {node.Previous} ? 1UL : 0UL",
                { IsFloat: true } => $"{CompactHelpers}.Xor({value}, {node.Previous})",
                { EnumUnderlying: not null } =>
                    $"unchecked((ulong){ScalarValue(node, value)} ^ (ulong){ScalarValue(node, node.Previous!)})",
                _ => $"{CompactHelpers}.ZigZag(unchecked((long){ScalarValue(node, value)} - {Prediction(node)}))",
            };
            _w.Line($"{node.Column} = {difference};");
        }

        private void DeclarePrevious(CompactNode sequence, CompactNode element, string previous, string before)
        {
            string type = IsRecord(element) || sequence.Columns ? element.TypeName : "long";

            if (sequence.DeltaOrder != 0)
            {
                _w.Line($"{type} {previous} = default;");
            }

            if (sequence.DeltaOrder == 2)
            {
                _w.Line($"{type} {before} = default;");
            }
        }

        private void AdvancePrevious(CompactNode sequence, string index, string current, string previous, string before)
        {
            if (sequence.DeltaOrder == 2)
            {
                // The first element has no direction yet, so the second is predicted to equal it.
                _w.Line($"{before} = {index} == 0 ? {current} : {previous};");
            }

            _w.Line($"{previous} = {current};");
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
                    _w.Line(
                        node.IsRelative
                            ? $"{target} = ({(node.Column is null ? Test(node.Flag) : $"{node.Column} != 0UL")}) != {node.Previous};"
                            : $"{target} = {Test(node.Flag)};"
                    );

                    break;
                case CompactKind.Scalar when node.IsRelative:
                    ReadRelative(target, node);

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

        private void ReadRelative(string target, CompactNode node)
        {
            string difference = NewLocal();

            if (node.IsFloat)
            {
                string raw = node.Method == "Single" ? "UInt32" : "UInt64";

                if (node.Column is not null)
                {
                    _w.Line($"{RawFloat(node)} {difference} = unchecked(({RawFloat(node)}){node.Column});");
                }
                else
                {
                    _w.Line($"{RawFloat(node)} {difference} = 0;");
                    _w.Open($"if ({Test(node.Flag)})");
                    _w.Line($"{difference} = {Test(node.Flag + 1)} ? reader.ReadCompact{raw}() : reader.Read{raw}();");
                    _w.Close();
                }

                _w.Line($"{target} = {CompactHelpers}.Xor({difference}, {node.Previous});");
            }
            else if (node.EnumUnderlying is not null)
            {
                _w.Line(
                    $"ulong {difference} = {node.Column ?? $"{Test(node.Flag)} ? reader.ReadCompactUInt64() : 0UL"};"
                );
                _w.Line(
                    $"{target} = unchecked(({node.TypeName})({node.EnumUnderlying})({difference} ^ (ulong){ScalarValue(node, node.Previous!)}));"
                );
            }
            else
            {
                _w.Line(
                    node.Column is null
                        ? $"long {difference} = {Test(node.Flag)} ? reader.ReadCompactInt64() : 0L;"
                        : $"long {difference} = {CompactHelpers}.UnZigZag({node.Column});"
                );
                string value = $"{CompactHelpers}.To{node.Method}(unchecked({Prediction(node)} + {difference}))";
                _w.Line($"{target} = {FromScalar(node, value)};");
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

            if (node.IsArray && element is { Method: "Byte", EnumUnderlying: null, Surrogate: null })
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

            string previous = $"{name}_p";
            string before = $"{name}_q";

            if (node.Columns)
            {
                int total = 0;
                AssignColumns(element, i => $"{name}_c[{i} * {name}_n + {name}_i]", ref total);
                _w.Line($"ulong[] {name}_c = reader.ReadCompactColumns({total}, {name}_n);");
            }

            DeclarePrevious(node, element, previous, before);
            _w.Open($"for (int {name}_i = 0; {name}_i < {name}_n; {name}_i++)");
            _w.Line($"{element.TypeName} {item} = default;");

            if (node.Columns)
            {
                ElementRecord(node, element, previous, before, name).Read(item, element);
                AdvancePrevious(node, $"{name}_i", item, previous, before);
            }
            else if (IsRecord(element))
            {
                CompactRecord record = node.DeltaOrder == 0
                    ? ElementRecord(node, element, name: name)
                    : ElementRecord(node, element, previous, before, name);
                record.ReadFlags();
                record.Read(item, element);

                if (node.DeltaOrder != 0)
                {
                    AdvancePrevious(node, $"{name}_i", item, previous, before);
                }
            }
            else if (node.DeltaOrder != 0)
            {
                string raw = $"{name}_r";
                _w.Line(
                    $"long {raw} = unchecked({Prediction(previous, node.DeltaOrder == 2 ? before : null)} + reader.ReadCompactInt64());"
                );
                _w.Line($"{item} = {FromScalar(element, $"{CompactHelpers}.To{element.Method}({raw})")};");
                AdvancePrevious(node, $"{name}_i", raw, previous, before);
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
                    _w.Line($"{target} = {FromScalar(node, $"reader.Read{ScalarMethod(node)}()")};");

                    break;
                default:
                    EmitValueRead(_w, target, node.Leaf!);

                    break;
            }
        }

        // ----- shared -----

        private static bool IsRecord(CompactNode node) =>
            node.Kind is CompactKind.Tuple or CompactKind.Struct or CompactKind.Nullable;

        private CompactRecord ElementRecord(
            CompactNode sequence,
            CompactNode element,
            string? previous = null,
            string? before = null,
            string? name = null
        ) => new(
            _w,
            (name ?? sequence.Local).TrimStart('_') + "_",
            new List<CompactNode> { element },
            0,
            previous,
            sequence.DeltaOrder == 2 ? before : null
        );

        /// <summary>The value as something the writer has a method for.</summary>
        private static string ScalarValue(CompactNode node, string value) =>
            node.Surrogate is { } surrogate ? $"{value}.{surrogate.Member}"
            : node.EnumUnderlying is null ? value
            : $"unchecked(({node.EnumUnderlying}){value})";

        private static string FromScalar(CompactNode node, string value) =>
            node.Surrogate is { } surrogate ? $"{surrogate.Factory}({value})"
            : node.EnumUnderlying is null ? value
            : $"({node.TypeName}){value}";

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
