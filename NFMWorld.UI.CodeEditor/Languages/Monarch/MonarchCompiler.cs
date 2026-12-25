using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NFMWorld.Reactor.CodeEditing;

// Monaco `monarchCompile.ts` and `monarchCommon.ts`.

/// <summary>The compiled grammar.</summary>
internal sealed class MonarchLexer
{
    public required string LanguageId { get; init; }
    public required bool IncludeLf { get; init; }
    public required bool IgnoreCase { get; init; }
    public int MaxStack => 100;
    public required string Start { get; init; }
    public required string TokenPostfix { get; init; }
    public required string DefaultToken { get; init; }
    public required bool UsesEmbedded { get; init; }
    public required Dictionary<string, MonarchRule[]> States { get; init; }
    public required (string Token, string Open, string Close)[] Brackets { get; init; }

    /// <summary>The action for unmatched text: <see cref="DefaultToken"/>.</summary>
    public required MonarchAction DefaultAction { get; init; }
    public required MonarchAttributes Attributes { get; init; }

    /// <summary>The rules of <paramref name="state"/> or of its closest parent (<c>a.b.c</c>, <c>a.b</c>, <c>a</c>).</summary>
    public MonarchRule[]? FindRules(string state)
    {
        while (state.Length > 0)
        {
            if (States.TryGetValue(state, out var rules))
                return rules;
            var dot = state.LastIndexOf('.');

            if (dot < 0)
                break;
            state = state[..dot];
        }

        return null;
    }
}

/// <summary>The grammar object itself, which <c>@attr</c> references and guards read.</summary>
internal sealed class MonarchAttributes(JsonElement json, string languageId, string defaultToken, bool ignoreCase)
{
    public JsonElement Json { get; } = json;
    public string LanguageId { get; } = languageId;
    public bool IgnoreCase { get; } = ignoreCase;

    public bool Exists(string name) =>
        name is "languageId" or "defaultToken" or "includeLF" or "ignoreCase" or "unicode" or "noThrow"
            or "usesEmbedded" or "stateNames" || Json.TryGetProperty(name, out _);

    /// <summary>The attribute when it is a string.</summary>
    public string? String(string name) => name switch
    {
        "languageId" => LanguageId,
        "defaultToken" => defaultToken,
        "includeLF" or "ignoreCase" or "unicode" or "noThrow" or "usesEmbedded" or "stateNames" => null,
        _ => Json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null,
    };
}

/// <summary>A rule's regex: compiled once, or per state when it uses <c>$Sn</c>.</summary>
internal sealed class MonarchRule
{
    public required string Name { get; init; }
    public required MonarchAction Action { get; init; }
    public required bool MatchOnlyAtLineStart { get; init; }

    /// <summary>The JavaScript source without the leading <c>^</c>.</summary>
    public required string Body { get; init; }

    /// <summary>Null when the body depends on the state.</summary>
    public required Regex? StaticAnchored { get; init; }

    private Regex? _staticUnanchored;
    private Dictionary<string, Regex>? _anchored;
    private Dictionary<string, Regex>? _unanchored;

    /// <summary>The regex anchored at the match position, for <paramref name="state"/>.</summary>
    public Regex Anchored(MonarchLexer lexer, string state) =>
        StaticAnchored ?? ForState(ref _anchored, lexer, state, true);

    /// <summary>The regex for searching a line.</summary>
    public Regex Unanchored(MonarchLexer lexer, string state) => StaticAnchored != null
        ? _staticUnanchored ??= MonarchCompiler.BuildRegex(lexer.LanguageId, Body, lexer.IgnoreCase)
        : ForState(ref _unanchored, lexer, state, false);

    private Regex ForState(ref Dictionary<string, Regex>? cache, MonarchLexer lexer, string state, bool anchored)
    {
        cache ??= new Dictionary<string, Regex>(StringComparer.Ordinal);

        if (cache.TryGetValue(state, out var regex))
            return regex;
        var source = MonarchCompiler.SubstituteMatchesInRegex(lexer.IgnoreCase, Body, state);
        regex = MonarchCompiler.BuildRegex(lexer.LanguageId, source, lexer.IgnoreCase, anchored);
        if (cache.Count >= MonarchCompiler.MaxDynamicRegexes)
            cache.Clear();
        cache.Add(state, regex);

        return regex;
    }
}

internal abstract class MonarchAction;

/// <summary>A bare token string (<c>keyword</c>, <c>@rematch</c>, <c>@brackets</c>).</summary>
internal sealed class TokenLiteralAction(string token) : MonarchAction
{
    public string Token { get; } = token;
}

/// <summary><c>{ token, next, ... }</c>.</summary>
internal sealed class TokenAction : MonarchAction
{
    public string Token { get; init; } = "";
    public string? Next { get; init; }
    public string? NextEmbedded { get; init; }
    public string? Log { get; init; }
    public string? SwitchTo { get; init; }
    public int GoBack { get; init; }
}

/// <summary>One action per regex group.</summary>
internal sealed class GroupAction(MonarchAction[] actions) : MonarchAction
{
    public MonarchAction[] Actions { get; } = actions;
}

internal sealed class CasesAction((MonarchGuard? Guard, MonarchAction Value)[] branches, bool hasEmbeddedEnd)
    : MonarchAction
{
    public bool HasEmbeddedEndInCases { get; } = hasEmbeddedEnd;

    /// <summary>The first matching case's action, or <c>defaultToken</c>.</summary>
    public MonarchAction Select(MonarchLexer lexer, string id, string[] matches, string state, bool eos)
    {
        foreach (var (guard, value) in branches)
        {
            if (guard == null || guard.Test(lexer.Attributes, id, matches, state, eos))
                return value;
        }

        return lexer.DefaultAction;
    }
}

/// <summary>A case's condition.</summary>
internal abstract class MonarchGuard
{
    public abstract bool Test(MonarchAttributes attributes, string id, string[] matches, string state, bool eos);
}

internal sealed class EosGuard : MonarchGuard
{
    public override bool Test(MonarchAttributes attributes, string id, string[] matches, string state, bool eos) => eos;
}

/// <summary>What a guard tests: <c>$#</c> (the match), <c>$n</c> or <c>$Sn</c>.</summary>
internal enum ScrutineeKind
{
    Id,
    Match,
    State,
}

internal abstract class ScrutineeGuard(ScrutineeKind kind, int index, bool negate) : MonarchGuard
{
    public sealed override bool Test(MonarchAttributes attributes, string id, string[] matches, string state, bool eos)
    {
        var scrutinee = kind switch
        {
            ScrutineeKind.Match => index < matches.Length ? matches[index] : "",
            ScrutineeKind.State => MonarchCompiler.StatePart(state, index) ?? "",
            _ => id,
        };

        return Holds(attributes, scrutinee, id, matches, state) != negate;
    }

    protected abstract bool Holds(MonarchAttributes attributes, string value, string id, string[] matches, string state);
}

internal sealed class WordsGuard(ScrutineeKind kind, int index, bool negate, HashSet<string> words)
    : ScrutineeGuard(kind, index, negate)
{
    protected override bool Holds(MonarchAttributes attributes, string value, string id, string[] matches, string state) =>
        words.Contains(attributes.IgnoreCase ? value.ToLowerInvariant() : value);
}

internal sealed class RegexGuard(ScrutineeKind kind, int index, bool negate, Regex regex)
    : ScrutineeGuard(kind, index, negate)
{
    protected override bool Holds(MonarchAttributes attributes, string value, string id, string[] matches, string state) =>
        MonarchCompiler.IsMatch(attributes.LanguageId, regex, value);
}

/// <summary>A regex with <c>$</c> substitutions. As in Monaco, <c>!~</c> is ignored here.</summary>
internal sealed class DynamicRegexGuard(ScrutineeKind kind, int index, string pattern)
    : ScrutineeGuard(kind, index, false)
{
    private readonly Dictionary<string, Regex> _cache = new(StringComparer.Ordinal);

    protected override bool Holds(MonarchAttributes attributes, string value, string id, string[] matches, string state)
    {
        var source = "^"
                     + MonarchCompiler.SubstituteMatches(
                         attributes.String,
                         attributes.IgnoreCase,
                         pattern,
                         id,
                         matches,
                         state
                     )
                     + "$";

        if (!_cache.TryGetValue(source, out var regex))
        {
            regex = MonarchCompiler.BuildRegex(
                attributes.LanguageId,
                MonarchCompiler.ExpandAttributes(attributes, source),
                attributes.IgnoreCase
            );
            if (_cache.Count >= MonarchCompiler.MaxDynamicRegexes)
                _cache.Clear();
            _cache.Add(source, regex);
        }

        return MonarchCompiler.IsMatch(attributes.LanguageId, regex, value);
    }
}

internal sealed class EqualsGuard(ScrutineeKind kind, int index, bool negate, string pattern)
    : ScrutineeGuard(kind, index, negate)
{
    private readonly bool _substitute = pattern.Contains('$');

    protected override bool Holds(MonarchAttributes attributes, string value, string id, string[] matches, string state) =>
        value
        == (_substitute
            ? MonarchCompiler.SubstituteMatches(attributes.String, attributes.IgnoreCase, pattern, id, matches, state)
            : pattern);
}

internal sealed class MonarchCompiler
{
    /// <summary>Rules nested deeper than this through <c>include</c> are an error.</summary>
    private const int MaxIncludeDepth = 64;

    public const int MaxDynamicRegexes = 64;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly Regex SubstitutionRegex = new(
        @"\$((\$)|(#)|([0-9][0-9]?)|[sS]([0-9][0-9]?)|@([0-9A-Za-z_]+))",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex StateReferenceRegex = new(@"\$[sS]([0-9][0-9]?)", RegexOptions.CultureInvariant);
    private static readonly Regex AttributeRegex = new("@([0-9A-Za-z_]+)", RegexOptions.CultureInvariant);

    private static readonly Regex GuardKeyRegex = new(
        @"^\$(([sS]?)([0-9][0-9]?)|#)(.*)\z",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex GuardWordRegex = new(@"^[0-9A-Za-z_]*\z", RegexOptions.CultureInvariant);
    private static readonly Regex GuardOperatorRegex = new(@"^(@|!@|~|!~|==|!=)(.*)\z", RegexOptions.CultureInvariant);
    private static readonly Regex GuardWordsRegex = new(@"^([0-9A-Za-z_]|\|)*\z", RegexOptions.CultureInvariant);

    private readonly MonarchAttributes _attributes;
    private readonly JsonElement _states;
    private bool _usesEmbedded;

    private MonarchCompiler(MonarchAttributes attributes, JsonElement states)
    {
        _attributes = attributes;
        _states = states;
    }

    private static MonarchException Error(string languageId, string message) => new($"{languageId}: {message}");

    private MonarchException Error(string message) => Error(_attributes.LanguageId, message);

    public static string FixCase(bool ignoreCase, string s) => ignoreCase ? s.ToLowerInvariant() : s;

    /// <summary>No <c>&amp;&lt;&gt;'"_</c> in token names.</summary>
    public static string Sanitize(string s)
    {
        if (s.AsSpan().IndexOfAny("&<>'\"_") < 0)
            return s;
        var result = new StringBuilder(s);
        foreach (var c in "&<>'\"_")
            result.Replace(c, '-');

        return result.ToString();
    }

    /// <summary>Part <paramref name="n"/> of <c>[state, ...state.split('.')]</c>, for <c>$Sn</c>.</summary>
    public static string? StatePart(string state, int n)
    {
        if (n == 0)
            return state;
        var parts = state.Split('.');

        return n <= parts.Length ? parts[n - 1] : null;
    }

    /// <summary><c>$$</c>, <c>$#</c>, <c>$n</c>, <c>$Sn</c> and <c>$@attr</c> in a token, state or guard string.</summary>
    public static string SubstituteMatches(
        Func<string, string?> attribute,
        bool ignoreCase,
        string s,
        string id,
        string[] matches,
        string state
    )
    {
        if (!s.Contains('$'))
            return s;

        return SubstitutionRegex.Replace(
            s,
            match =>
            {
                var groups = match.Groups;

                if (groups[2].Success)
                    return "$";
                if (groups[3].Success)
                    return FixCase(ignoreCase, id);
                if (groups[4].Success && int.Parse(groups[4].ValueSpan) is var n && n < matches.Length)
                    return FixCase(ignoreCase, matches[n]);
                if (groups[6].Success && attribute(groups[6].Value) is { } value)
                    return value;
                if (groups[5].Success && StatePart(state, int.Parse(groups[5].ValueSpan)) is { } part)
                    return FixCase(ignoreCase, part);

                return "";
            }
        );
    }

    private static string EscapeRegex(string s)
    {
        var result = new StringBuilder(s.Length);

        foreach (var c in s)
        {
            if (@"\{}*+?|^$.[]()".Contains(c))
                result.Append('\\');
            result.Append(c);
        }

        return result.ToString();
    }

    /// <summary><c>$Sn</c> in a regex source.</summary>
    public static string SubstituteMatchesInRegex(bool ignoreCase, string s, string state) =>
        StateReferenceRegex.Replace(s, match => StatePart(state, int.Parse(match.Groups[1].ValueSpan)) is { } part
            ? EscapeRegex(FixCase(ignoreCase, part))
            : "");

    /// <summary>Compiles a JavaScript regex source, optionally anchored at the match position.</summary>
    public static Regex BuildRegex(string languageId, string source, bool ignoreCase, bool anchored = false)
    {
        try
        {
            var pattern = JsRegex.Translate(source, ignoreCase);

            if (anchored)
            {
                // Checked on its own first, so the wrapper cannot repair unbalanced parentheses.
                _ = new Regex(pattern, RegexOptions.CultureInvariant);
                pattern = @"\G(?:" + pattern + ")";
            }

            return new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            throw Error(languageId, $"invalid regular expression /{source}/: {e.Message}");
        }
    }

    public static bool IsMatch(string languageId, Regex regex, string value)
    {
        try
        {
            return regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException e)
        {
            throw Error(languageId, $"regular expression /{regex}/ failed: {e.Message}");
        }
    }

    /// <summary>Expands <c>@attr</c> references (up to 5 levels) and <c>@@</c>.</summary>
    public static string ExpandAttributes(MonarchAttributes attributes, string source)
    {
        if (!source.Contains('@'))
            return source;
        var s = source.Replace("@@", "\u0001");

        for (var level = 0; level < 5; level++)
        {
            var expanded = false;
            var current = s;
            s = AttributeRegex.Replace(
                current,
                match =>
                {
                    expanded = true;
                    var name = match.Groups[1].Value;

                    if (attributes.String(name) is { } value)
                        return value.Length == 0 ? "" : "(?:" + value + ")";

                    throw Error(attributes.LanguageId, attributes.Exists(name)
                        ? $"attribute reference '{name}' must be a string, used at: {current}"
                    : $"language definition does not contain attribute '{name}', used at: {current}");
                }
            );

            if (!expanded)
                break;
        }

        return s.Replace('\u0001', '@');
    }

    /// <summary>A property that is present and not null.</summary>
    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        value = default;

        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out value)
               && value.ValueKind != JsonValueKind.Null;
    }

    private static string? GetString(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private bool StateExists(string state)
    {
        while (state.Length > 0)
        {
            if (TryGet(_states, state, out _))
                return true;
            var dot = state.LastIndexOf('.');

            if (dot < 0)
                break;
            state = state[..dot];
        }

        return false;
    }

    private MonarchRule Rule(string name, JsonElement regex, MonarchAction action)
    {
        var source = regex.GetString()!;
        var atLineStart = source.StartsWith('^');
        var body = ExpandAttributes(_attributes, atLineStart ? source[1..] : source);

        return new MonarchRule
        {
            Name = name,
            Action = action,
            MatchOnlyAtLineStart = atLineStart,
            Body = body,
            // A `$Sn` body is checked when first used, like Monaco.
            StaticAnchored = StateReferenceRegex.IsMatch(body)
                ? null
                : BuildRegex(_attributes.LanguageId, body, _attributes.IgnoreCase, true),
        };
    }

    private string RuleName(string name, JsonElement regex) => regex.ValueKind == JsonValueKind.String
        ? $"{name}: {regex.GetString()}"
        : throw Error($"rules must start with a match string or regular expression: {name}");

    /// <param name="next">The third element of an array rule, overriding the object's own <c>next</c>.</param>
    private MonarchAction Action(string ruleName, JsonElement? element, JsonElement? next = null)
    {
        if (element is not { } action || action.ValueKind is JsonValueKind.Null or JsonValueKind.False)
            return new TokenAction();

        switch (action.ValueKind)
        {
            case JsonValueKind.String:
                var literal = action.GetString()!;

                return literal.Length == 0 ? new TokenAction() : new TokenLiteralAction(literal);
            case JsonValueKind.Array:

                return new GroupAction(action.EnumerateArray().Select(item => Action(ruleName, item)).ToArray());
            case JsonValueKind.Object when TryGet(action, "token", out var token):

                if (token.ValueKind != JsonValueKind.String)
                    throw Error($"a 'token' attribute must be of type string, in rule: {ruleName}");
                if (next == null && action.TryGetProperty("next", out var ownNext))
                    next = ownNext;

                return FullAction(ruleName, token.GetString()!, action, next);
            case JsonValueKind.Object when TryGet(action, "cases", out var cases):

                return Cases(ruleName, cases);
            default:

                throw Error(
                    $"an action must be a string, an object with a 'token' or 'cases' attribute, or an array of actions; in rule: {ruleName}"
                );
        }
    }

    private TokenAction FullAction(string ruleName, string token, JsonElement action, JsonElement? nextElement)
    {
        if (GetString(action, "bracket") is { } bracket and not ("@open" or "@close"))
            throw Error($"a 'bracket' attribute must be either '@open' or '@close', in rule: {ruleName}");

        string? next = null;

        if (nextElement is { ValueKind: not (JsonValueKind.Null or JsonValueKind.False) } value)
        {
            if (value.ValueKind != JsonValueKind.String)
                throw Error($"the next state must be a string value in rule: {ruleName}");
            var written = value.GetString()!;

            if (written.Length > 0)
            {
                next = written;

                if (next is not ("@pop" or "@push" or "@popall"))
                {
                    if (next.StartsWith('@'))
                        next = next[1..];

                    if (!next.Contains('$') && !StateExists(next))
                        throw Error($"the next state '{written}' is not defined in rule: {ruleName}");
                }
            }
        }

        var nextEmbedded = GetString(action, "nextEmbedded");
        _usesEmbedded |= nextEmbedded != null;

        return new TokenAction
        {
            Token = token,
            Next = next,
            NextEmbedded = nextEmbedded,
            Log = GetString(action, "log"),
            SwitchTo = GetString(action, "switchTo"),
            GoBack = TryGet(action, "goBack", out var goBack) && goBack.ValueKind == JsonValueKind.Number
                ? (int)goBack.GetDouble()
                : 0,
        };
    }

    private CasesAction Cases(string ruleName, JsonElement cases)
    {
        var branches = new List<(MonarchGuard?, MonarchAction)>();
        var hasEmbeddedEnd = false;

        if (cases.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in cases.EnumerateObject())
            {
                var value = Action(ruleName, property.Value);
                var guard = property.Name switch
                {
                    "@default" or "@" or "" => null,
                    "@eos" => new EosGuard(),
                    var key => Guard(ruleName, key),
                };
                hasEmbeddedEnd |= value switch
                {
                    TokenAction full => full.NextEmbedded is "@pop" or "@popall",
                    CasesAction nested => nested.HasEmbeddedEndInCases,
                    _ => false,
                };
                branches.Add((guard, value));
            }
        }

        return new CasesAction(branches.ToArray(), hasEmbeddedEnd);
    }

    private MonarchGuard Guard(string ruleName, string key)
    {
        var kind = ScrutineeKind.Id;
        var index = 0;
        var oppat = key;
        var match = GuardKeyRegex.Match(key);

        if (match.Success)
        {
            if (match.Groups[3].Success)
            {
                index = int.Parse(match.Groups[3].ValueSpan);
                kind = match.Groups[2].Length > 0 ? ScrutineeKind.State : ScrutineeKind.Match;
            }

            oppat = match.Groups[4].Value;
        }

        string op, pattern;
        if (oppat.Length == 0)
            (op, pattern) = ("!=", "");
        else if (GuardWordRegex.IsMatch(oppat))
            (op, pattern) = ("==", oppat);
        else if (GuardOperatorRegex.Match(oppat) is { Success: true } operation)
            (op, pattern) = (operation.Groups[1].Value, operation.Groups[2].Value);
        else
            (op, pattern) = ("~", oppat);

        HashSet<string> Words(IEnumerable<string> words) => new(
            words.Select(word => FixCase(_attributes.IgnoreCase, word)),
            StringComparer.Ordinal
        );

        if (op is "~" or "!~" && GuardWordsRegex.IsMatch(pattern))
            return new WordsGuard(kind, index, op == "!~", Words(pattern.Split('|')));

        if (op is "@" or "!@")
        {
            if (!TryGet(_attributes.Json, pattern, out var target))
                throw Error($"the @ match target '{pattern}' is not defined, in rule: {ruleName}");
            if (target.ValueKind != JsonValueKind.Array
                || target.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                throw Error($"the @ match target '{pattern}' must be an array of strings, in rule: {ruleName}");

            return new WordsGuard(
                kind,
                index,
                op == "!@",
                Words(target.EnumerateArray().Select(item => item.GetString()!))
            );
        }

        if (op is "~" or "!~")
        {
            if (pattern.Contains('$'))
                return new DynamicRegexGuard(kind, index, pattern);
            var source = ExpandAttributes(_attributes, $"^{pattern}$");

            return new RegexGuard(
                kind,
                index,
                op == "!~",
                BuildRegex(_attributes.LanguageId, source, _attributes.IgnoreCase)
            );
        }

        return new EqualsGuard(kind, index, op == "!=", FixCase(_attributes.IgnoreCase, pattern));
    }

    private void AddRules(string state, List<MonarchRule> output, JsonElement rules, int depth)
    {
        if (rules.ValueKind != JsonValueKind.Array)
            throw Error($"the rules of '{state}' must be an array");
        if (depth > MaxIncludeDepth)
            throw Error($"includes nested too deeply at: {state}");

        foreach (var rule in rules.EnumerateArray())
        {
            if (TryGet(rule, "include", out var include))
            {
                if (include.ValueKind != JsonValueKind.String)
                    throw Error($"an 'include' attribute must be a string at: {state}");
                var name = include.GetString()!;
                if (name.StartsWith('@'))
                    name = name[1..];

                if (!TryGet(_states, name, out var target))
                    throw Error($"include target '{name}' is not defined at: {state}");
                AddRules($"{state}.{name}", output, target, depth + 1);

                continue;
            }

            if (rule.ValueKind == JsonValueKind.Array && rule.GetArrayLength() is >= 1 and <= 3)
            {
                var length = rule.GetArrayLength();
                var name = RuleName(state, rule[0]);
                MonarchAction action;

                if (length == 3)
                {
                    action = rule[1].ValueKind switch
                    {
                        JsonValueKind.String => FullAction(name, rule[1].GetString()!, default, rule[2]),
                        JsonValueKind.Object => Action(name, rule[1], rule[2]),
                        // An array keeps its own actions; Monaco ignores the `next`.
                        JsonValueKind.Array => Action(name, rule[1]),
                        _ => throw Error(
                            $"a next state as the last element of a rule can only be given if the action is either an object or a string, at: {state}"
                        ),
                    };
                }
                else
                {
                    action = Action(name, length == 2 ? rule[1] : null);
                }

                output.Add(Rule(name, rule[0], action));
            }
            else if (TryGet(rule, "regex", out var regex))
            {
                var name = RuleName(GetString(rule, "name") ?? state, regex);
                var action = Action(name, rule.TryGetProperty("action", out var value) ? value : null);
                output.Add(Rule(name, regex, action));
            }
            else
            {
                throw Error(
                    $"a rule must either be an array, or an object with a 'regex' or 'include' field at: {state}"
                );
            }
        }
    }

    /// <summary>Checks <paramref name="json"/> and compiles it into a lexer.</summary>
    public static MonarchLexer Compile(string languageId, JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
            throw new MonarchException("Monarch: expecting a language definition object");
        json = json.Clone();
        bool Flag(string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        var ignoreCase = Flag("ignoreCase");
        var tokenPostfix = GetString(json, "tokenPostfix") ?? $".{languageId}";
        var defaultToken = GetString(json, "defaultToken") ?? "source";

        if (!TryGet(json, "tokenizer", out var states) || states.ValueKind != JsonValueKind.Object)
            throw Error(languageId, "a language definition must define the 'tokenizer' attribute as an object");

        var attributes = new MonarchAttributes(json, languageId, defaultToken, ignoreCase);
        var compiler = new MonarchCompiler(attributes, states);
        var start = GetString(json, "start");
        var tokenizer = new Dictionary<string, MonarchRule[]>(StringComparer.Ordinal);

        foreach (var state in states.EnumerateObject())
        {
            start ??= state.Name;
            var compiled = new List<MonarchRule>();
            compiler.AddRules($"tokenizer.{state.Name}", compiled, state.Value, 0);
            tokenizer[state.Name] = compiled.ToArray();
        }

        return new MonarchLexer
        {
            LanguageId = languageId,
            IncludeLf = Flag("includeLF"),
            IgnoreCase = ignoreCase,
            Start = start ?? "",
            TokenPostfix = tokenPostfix,
            DefaultToken = defaultToken,
            UsesEmbedded = compiler._usesEmbedded,
            States = tokenizer,
            Brackets = CompileBrackets(languageId, json, ignoreCase, tokenPostfix),
            DefaultAction = new TokenLiteralAction(defaultToken),
            Attributes = attributes,
        };
    }

    private static (string, string, string)[] CompileBrackets(
        string languageId,
        JsonElement json,
        bool ignoreCase,
        string tokenPostfix
    )
    {
        if (!TryGet(json, "brackets", out var brackets))
        {
            return
            [
                ("delimiter.curly" + tokenPostfix, "{", "}"),
                ("delimiter.square" + tokenPostfix, "[", "]"),
                ("delimiter.parenthesis" + tokenPostfix, "(", ")"),
                ("delimiter.angle" + tokenPostfix, "<", ">"),
            ];
        }

        if (brackets.ValueKind != JsonValueKind.Array)
            throw Error(languageId, "the 'brackets' attribute must be defined as an array");
        var result = new List<(string, string, string)>();

        foreach (var item in brackets.EnumerateArray())
        {
            JsonElement open = default, close = default, token = default;

            if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 3)
                (open, close, token) = (item[0], item[1], item[2]);
            else if (item.ValueKind == JsonValueKind.Object)
            {
                item.TryGetProperty("open", out open);
                item.TryGetProperty("close", out close);
                item.TryGetProperty("token", out token);
            }

            if (open.ValueKind != JsonValueKind.String
                || close.ValueKind != JsonValueKind.String
                || token.ValueKind != JsonValueKind.String)
                throw Error(languageId, "every element in the 'brackets' array must be a '{open,close,token}' object or array");
            if (open.GetString() == close.GetString())
                throw Error(
                    languageId,
                    $"open and close brackets in a 'brackets' attribute must be different: {open.GetString()}\n hint: use the 'bracket' attribute if matching on equal brackets is required."
                );
            result.Add((token.GetString() + tokenPostfix, FixCase(ignoreCase, open.GetString()!),
                FixCase(ignoreCase, close.GetString()!)));
        }

        return result.ToArray();
    }
}
