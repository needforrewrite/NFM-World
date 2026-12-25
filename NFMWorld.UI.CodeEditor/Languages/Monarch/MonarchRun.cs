using System.Text.RegularExpressions;

namespace NFMWorld.Reactor.CodeEditing;

// Monaco `monarchLexer.ts`: running a compiled grammar over a line.

/// <summary>Monaco `MonarchClassicTokensCollector`.</summary>
internal sealed class MonarchCollector
{
    public List<MonarchToken> Tokens { get; } = [];
    private string _language = "";
    private string? _lastType;
    private string? _lastLanguage;

    public void EnterLanguage(string languageId) => _language = languageId;

    public void Emit(int offset, string type)
    {
        if (_lastType == type && _lastLanguage == _language)
            return;
        _lastType = type;
        _lastLanguage = _language;
        Tokens.Add(new MonarchToken(offset, type, _language));
    }

    public MonarchState? NestedLanguageTokenize(
        string line,
        bool hasEol,
        EmbeddedLanguageData data,
        int offsetDelta,
        IEmbeddedLanguages embedded
    )
    {
        if (embedded.Tokenizer(data.LanguageId) is not { } tokenizer)
        {
            EnterLanguage(data.LanguageId);
            Emit(offsetDelta, "");

            return data.State;
        }

        var nested = tokenizer.TryTokenize(line, data.State ?? tokenizer.InitialState, hasEol, embedded);
        foreach (var token in nested.Tokens)
            Tokens.Add(token with { Start = token.Start + offsetDelta });
        _lastType = null;
        _lastLanguage = null;
        _language = "";

        return nested.EndState;
    }
}

internal readonly struct MonarchRun(
    MonarchTokenizer tokenizer,
    IEmbeddedLanguages embeddedLanguages,
    MonarchCollector collector)
{
    private MonarchLexer Lexer => tokenizer.Lexer;

    private MonarchException Error(string message) => new($"{Lexer.LanguageId}: {message}");

    private static string RuleName(MonarchRule? rule) => rule?.Name ?? "(unknown)";

    /// <summary>The compiled lexer's string fields, for <c>$@attr</c> in actions.</summary>
    private static string? RuntimeAttribute(MonarchLexer lexer, string name) => name switch
    {
        "languageId" => lexer.LanguageId,
        "start" => lexer.Start,
        "tokenPostfix" => lexer.TokenPostfix,
        "defaultToken" => lexer.DefaultToken,
        _ => null,
    };

    private string Substitute(string s, string id, string[] matches, string state)
    {
        if (!s.Contains('$'))
            return s;
        var lexer = Lexer;

        return MonarchCompiler.SubstituteMatches(
            name => RuntimeAttribute(lexer, name),
            lexer.IgnoreCase,
            s,
            id,
            matches,
            state
        );
    }

    public MonarchState Tokenize(string line, bool hasEol, MonarchState state) => state.Embedded != null
        ? NestedTokenize(line, hasEol, state, 0)
        : MyTokenize(line, hasEol, state, 0);

    private int? FindLeavingNestedLanguageOffset(string line, MonarchState state)
    {
        var top = state.Top;
        var rules = Lexer.FindRules(top) ?? throw Error($"tokenizer state is not defined: {top}");
        int? popOffset = null;
        var hasEmbeddedPopRule = false;

        foreach (var rule in rules)
        {
            var pops = rule.Action switch
            {
                TokenAction full => full.NextEmbedded == "@pop",
                CasesAction cases => cases.HasEmbeddedEndInCases,
                _ => false,
            };

            if (!pops)
                continue;
            hasEmbeddedPopRule = true;
            var match = Match(rule, rule.Unanchored(Lexer, top), line, 0);

            if (!match.Success || (match.Index != 0 && rule.MatchOnlyAtLineStart))
                continue;
            if (popOffset == null || match.Index < popOffset)
                popOffset = match.Index;
        }

        if (!hasEmbeddedPopRule)
            throw Error($"no rule containing nextEmbedded: \"@pop\" in tokenizer embedded state: {top}");

        return popOffset;
    }

    private Match Match(MonarchRule rule, Regex regex, string line, int start)
    {
        try
        {
            return regex.Match(line, start);
        }
        catch (RegexMatchTimeoutException e)
        {
            throw Error($"regular expression failed in rule {rule.Name}: {e.Message}");
        }
    }

    private MonarchState NestedTokenize(string line, bool hasEol, MonarchState state, int offsetDelta)
    {
        var data = state.Embedded!;

        if (FindLeavingNestedLanguageOffset(line, state) is not { } popOffset)
        {
            // The embedded language doesn't end on this line.
            var nestedEnd = collector.NestedLanguageTokenize(line, hasEol, data, offsetDelta, embeddedLanguages);

            return new MonarchState(state.States, data with { State = nestedEnd });
        }

        if (popOffset > 0)
            collector.NestedLanguageTokenize(line[..popOffset], false, data, offsetDelta, embeddedLanguages);

        return MyTokenize(line[popOffset..], hasEol, state, offsetDelta + popOffset);
    }

    private EmbeddedLanguageData NestedEmbeddedLanguageData(string name) =>
        embeddedLanguages.LanguageId(name) is { } languageId
            ? new EmbeddedLanguageData(languageId, embeddedLanguages.Tokenizer(languageId)?.InitialState)
            : new EmbeddedLanguageData(name, null);

    private static string[] Groups(Match match)
    {
        var groups = new string[match.Groups.Count];
        for (var i = 0; i < groups.Length; i++)
            groups[i] = match.Groups[i].Value;

        return groups;
    }

    private MonarchState MyTokenize(string lineWithoutLf, bool hasEol, MonarchState lineState, int offsetDelta)
    {
        var lexer = Lexer;
        collector.EnterLanguage(lexer.LanguageId);
        var line = hasEol && lexer.IncludeLf ? lineWithoutLf + "\n" : lineWithoutLf;
        var lineLength = line.Length;

        var embedded = lineState.Embedded;
        // Copied on every change, so the incoming state is never modified.
        var stack = lineState.States;
        var pos = 0;

        // Pending group matches: the actions for the regex's groups.
        MonarchAction[]? groupActions = null;
        string[] groupMatches = [];
        var groupIndex = 0;
        MonarchRule? groupRule = null;

        // Evaluate rules at least once for an empty line (microsoft/monaco-editor#1235).
        var forceEvaluation = true;

        while (forceEvaluation || pos < lineLength)
        {
            var pos0 = pos;
            var stackLength0 = stack.Length;
            var groupLength0 = groupActions == null ? 0 : groupActions.Length - groupIndex;
            var state = stack.Length > 0 ? stack[^1] : "";

            string matched;
            string[]? matches = null;
            Match? match = null;
            MonarchAction action;
            MonarchRule? rule = null;
            string? enteringEmbeddedLanguage = null;

            if (groupActions != null)
            {
                // Process group matches first.
                matches = groupMatches;
                matched = groupMatches[groupIndex + 1];
                action = groupActions[groupIndex];
                rule = groupRule;
                if (++groupIndex == groupActions.Length)
                    groupActions = null;
            }
            else
            {
                if (!forceEvaluation && pos >= lineLength)
                    break;
                forceEvaluation = false;
                var rules = lexer.FindRules(state) ?? throw Error($"tokenizer state is not defined: {state}");

                foreach (var candidate in rules)
                {
                    if (pos != 0 && candidate.MatchOnlyAtLineStart)
                        continue;
                    var found = Match(candidate, candidate.Anchored(lexer, state), line, pos);

                    if (!found.Success)
                        continue;
                    match = found;
                    rule = candidate;

                    break;
                }

                if (match != null)
                {
                    matched = match.Value;
                    action = rule!.Action;
                }
                else
                {
                    // Nothing matched: advance one character with the default token.
                    var length = pos >= lineLength ? 0 :
                        char.IsHighSurrogate(line[pos]) && pos + 1 < lineLength && char.IsLowSurrogate(line[pos + 1])
                            ? 2
                            : 1;
                    matched = line.Substring(pos, length);
                    action = lexer.DefaultAction;
                }
            }

            pos += matched.Length;

            // A bare token needs no captures.
            if (action is not TokenLiteralAction)
                matches ??= match != null ? Groups(match) : [matched];

            // Resolve `cases`.
            while (action is CasesAction cases)
                action = cases.Select(lexer, matched, matches!, state, pos == lineLength);

            var result = "";

            if (action is GroupAction group)
            {
                if (groupActions != null)
                    throw Error($"groups cannot be nested: {RuleName(rule)}");
                matches ??= match != null ? Groups(match) : [matched];

                if (matches.Length != group.Actions.Length + 1)
                    throw Error(
                        $"matched number of groups does not match the number of actions in rule: {RuleName(rule)}"
                    );
                var total = 0;
                for (var i = 1; i < matches.Length; i++)
                    total += matches[i].Length;

                if (total != matched.Length || group.Actions.Length == 0)
                    throw Error(
                        $"with groups, all characters should be matched in consecutive groups in rule: {RuleName(rule)}"
                    );
                pos -= matched.Length;
                groupActions = group.Actions;
                groupMatches = matches;
                groupIndex = 0;
                groupRule = rule;

                continue;
            }

            if (action is TokenLiteralAction literal)
            {
                result = literal.Token;
            }
            else if (action is TokenAction full)
            {
                result = Substitute(full.Token, matched, matches!, state);

                if (full.NextEmbedded is { } nextEmbedded)
                {
                    if (nextEmbedded == "@pop")
                    {
                        if (embedded == null)
                            throw Error("cannot pop embedded language if not inside one");
                        embedded = null;
                    }
                    else if (embedded != null)
                    {
                        throw Error("cannot enter embedded language from within an embedded language");
                    }
                    else
                    {
                        enteringEmbeddedLanguage = Substitute(nextEmbedded, matched, matches!, state);
                    }
                }

                if (full.GoBack != 0)
                {
                    pos = Math.Clamp(pos - full.GoBack, 0, lineLength);
                    if (pos > 0
                        && pos < lineLength
                        && char.IsLowSurrogate(line[pos])
                        && char.IsHighSurrogate(line[pos - 1]))
                        pos--;
                }

                if (!string.IsNullOrEmpty(full.SwitchTo))
                {
                    var nextState = Substitute(full.SwitchTo, matched, matches!, state);
                    if (nextState.StartsWith('@'))
                        nextState = nextState[1..];

                    if (lexer.FindRules(nextState) == null)
                        throw Error(
                            $"trying to switch to a state '{nextState}' that is undefined in rule: {RuleName(rule)}"
                        );
                    stack = stack.Length == 0 ? [nextState] : [.. stack.AsSpan(0, stack.Length - 1), nextState];
                }
                else if (full.Next is { } next)
                {
                    switch (next)
                    {
                        case "@push":

                            if (stack.Length >= lexer.MaxStack)
                                throw Error(
                                    $"maximum tokenizer stack size reached: [{state},{(stack.Length >= 2 ? stack[^2] : "")},...]"
                                );
                            stack = [.. stack, state];

                            break;
                        case "@pop":

                            if (stack.Length <= 1)
                                throw Error($"trying to pop an empty stack in rule: {RuleName(rule)}");
                            stack = stack[..^1];

                            break;
                        case "@popall":
                            if (stack.Length > 1)
                                stack = stack[..1];

                            break;
                        default:
                            var nextState = Substitute(next, matched, matches!, state);
                            if (nextState.StartsWith('@'))
                                nextState = nextState[1..];

                            if (lexer.FindRules(nextState) == null)
                                throw Error(
                                    $"trying to set a next state '{nextState}' that is undefined in rule: {RuleName(rule)}"
                                );
                            stack = [.. stack, nextState];

                            break;
                    }
                }

                if (!string.IsNullOrEmpty(full.Log))
                    MonarchTokenizer.Log?.Invoke($"{lexer.LanguageId}: {Substitute(full.Log, matched, matches!, state)}");
            }

            if (result == "@rematch")
            {
                pos -= matched.Length;
                matched = "";
                result = "";

                // `nextEmbedded` still switches the language.
                if (enteringEmbeddedLanguage != null)
                    return EnterEmbeddedLanguage(
                        enteringEmbeddedLanguage,
                        pos,
                        lineLength,
                        lineWithoutLf,
                        hasEol,
                        stack,
                        offsetDelta
                    );
            }

            // Check progress.
            if (matched.Length == 0)
            {
                var groupLength = groupActions == null ? 0 : groupActions.Length - groupIndex;

                if (lineLength == 0
                    || stackLength0 != stack.Length
                    || (stack.Length > 0 ? stack[^1] : "") != state
                    || groupLength != groupLength0)
                    continue;

                throw Error($"no progress in tokenizer in rule: {RuleName(rule)}");
            }

            string type;

            if (result.StartsWith("@brackets", StringComparison.Ordinal))
            {
                var bracket = FindBracket(matched)
                              ?? throw Error($"@brackets token returned but no bracket defined as: {matched}");
                type = tokenizer.BracketType(bracket, result);
            }
            else
            {
                type = tokenizer.TokenType(result);
            }

            if (pos0 < lineWithoutLf.Length)
                collector.Emit(pos0 + offsetDelta, type);

            if (enteringEmbeddedLanguage != null)
                return EnterEmbeddedLanguage(
                    enteringEmbeddedLanguage,
                    pos,
                    lineLength,
                    lineWithoutLf,
                    hasEol,
                    stack,
                    offsetDelta
                );
        }

        var end = new MonarchState(stack, embedded);

        // Most lines end as they began; keep one instance for those.
        return end.Equals(lineState) ? lineState : end;
    }

    private MonarchState EnterEmbeddedLanguage(
        string language,
        int pos,
        int lineLength,
        string lineWithoutLf,
        bool hasEol,
        string[] stack,
        int offsetDelta
    )
    {
        var state = new MonarchState(stack, NestedEmbeddedLanguageData(language));

        if (pos >= lineLength)
            return state;
        // The embedded language starts on this line.
        var rest = lineWithoutLf[Math.Min(pos, lineWithoutLf.Length)..];

        return NestedTokenize(rest, hasEol, state, offsetDelta + pos);
    }

    /// <summary>The token of the bracket <paramref name="matched"/> opens or closes.</summary>
    private string? FindBracket(string matched)
    {
        matched = MonarchCompiler.FixCase(Lexer.IgnoreCase, matched);

        foreach (var (token, open, close) in Lexer.Brackets)
        {
            if (open == matched || close == matched)
                return token;
        }

        return null;
    }
}
