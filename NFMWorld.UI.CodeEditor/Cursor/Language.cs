namespace NFMWorld.Reactor.CodeEditing;

/// <summary>The kind of token a character belongs to, as far as editing cares (Monaco <c>StandardTokenType</c>).</summary>
public enum StandardTokenType
{
    /// <summary>Code, or anything not covered below.</summary>
    Other,
    /// <summary>Inside a comment.</summary>
    Comment,
    /// <summary>Inside a string literal.</summary>
    String,
    /// <summary>Inside a regular expression literal.</summary>
    RegEx,
}

internal static class StandardTokenTypeExtensions
{
    /// <summary>Monaco <c>ignoreBracketsInToken</c>.</summary>
    public static bool IgnoresBrackets(this StandardTokenType type) => type != StandardTokenType.Other;
}

/// <summary>The language configuration and token information the language-aware editing functions use.</summary>
public sealed class LanguageContext(LanguageConfiguration config, Func<TextPosition, StandardTokenType> tokenTypeAt)
{
    public LanguageConfiguration Config { get; } = config;

    /// <summary>The token type of the character just before <paramref name="position"/>.</summary>
    public Func<TextPosition, StandardTokenType> TokenTypeAt { get; } = tokenTypeAt;

    /// <summary>The token type a character typed at a position would get; guessed from neighbours when null.</summary>
    public Func<TextPosition, char, StandardTokenType>? TokenTypeIfInserting { get; init; }

    /// <summary>A context without token information: every character is <see cref="StandardTokenType.Other"/>.</summary>
    public static LanguageContext Untokenized(LanguageConfiguration config) =>
        new(config, static _ => StandardTokenType.Other);

    public LanguageContext WithTokenTypeIfInserting(Func<TextPosition, char, StandardTokenType> f) =>
        new(Config, TokenTypeAt) { TokenTypeIfInserting = f };
}

/// <summary>Monaco <c>StandardAutoClosingPairConditional</c>.</summary>
internal sealed class ResolvedAutoClosingPair
{
    public string Open { get; }
    public string Close { get; }
    private readonly bool _inString;
    private readonly bool _inComment;
    private readonly bool _inRegex;

    public ResolvedAutoClosingPair(string open, string close, IReadOnlyList<NotIn> notIn)
    {
        Open = open;
        Close = close;
        _inString = !notIn.Contains(NotIn.String);
        _inComment = !notIn.Contains(NotIn.Comment);
        _inRegex = !notIn.Contains(NotIn.Regex);
    }

    public int OpenLen => Open.Length;
    public int CloseLen => Close.Length;

    public bool IsOk(StandardTokenType token) => token switch
    {
        StandardTokenType.Other => true,
        StandardTokenType.Comment => _inComment,
        StandardTokenType.String => _inString,
        StandardTokenType.RegEx => _inRegex,
        _ => false,
    };

    /// <summary>Monaco <c>findNeutralCharacter</c>: a character in [0-9a-zA-Z] in neither opening nor closing text.</summary>
    public char? FindNeutralCharacter()
    {
        foreach (var c in "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ")
        {
            if (!Open.Contains(c) && !Close.Contains(c))
                return c;
        }

        return null;
    }
}

/// <summary>The language configuration resolved the way Monaco's <c>ResolvedLanguageConfiguration</c> does.</summary>
internal sealed class LanguageSupport
{
    private const string DefaultAutocloseBeforeQuotes = ";:.,=}])> \n\t";
    private const string DefaultAutocloseBeforeBrackets = "'\"`;:.,=}])> \n\t";

    private readonly List<(Pattern Open, Pattern Close)>? _onEnterBrackets;
    private readonly Pattern? _bracketRegex;
    private readonly string _autoCloseBeforeQuotes;
    private readonly string _autoCloseBeforeBrackets;

    public LanguageContext Context { get; }
    public List<ResolvedAutoClosingPair> AutoClosingPairs { get; }
    public List<(string Open, string Close)> SurroundingPairs { get; }
    public string? BlockCommentStart { get; }

    public LanguageSupport(LanguageContext ctx)
    {
        Context = ctx;
        var config = ctx.Config;
        AutoClosingPairs = config.AutoClosingPairs.Count > 0
            ? config.AutoClosingPairs.Select(p => new ResolvedAutoClosingPair(p.Open, p.Close, p.NotIn)).ToList()
            : config.Brackets.Select(b => new ResolvedAutoClosingPair(b.Open, b.Close, [])).ToList();
        SurroundingPairs = config.SurroundingPairs.Count > 0
            ? config.SurroundingPairs.Select(p => (p.Open, p.Close)).ToList()
            : AutoClosingPairs.Select(p => (p.Open, p.Close)).ToList();

        var hasOnEnter = config.Brackets.Count > 0
                         || config.IndentationRules is not null
                         || config.OnEnterRules.Count > 0;

        if (hasOnEnter)
        {
            var brackets = config.Brackets.Count == 0
                ? new List<(string Open, string Close)> { ("(", ")"), ("{", "}"), ("[", "]") }
                : config.Brackets.ToList();
            _onEnterBrackets = [];

            foreach (var (open, close) in brackets)
            {
                var openSrc = EscapeRegex(open);
                if (open.Length > 0 && IsWordChar(open[0]))
                    openSrc = "\\b" + openSrc;
                openSrc += "\\s*$";
                var closeSrc = EscapeRegex(close);
                if (close.Length > 0 && IsWordChar(close[^1]))
                    closeSrc += "\\b";
                closeSrc = "^\\s*" + closeSrc;
                var openRe = new Pattern(openSrc, "");
                var closeRe = new Pattern(closeSrc, "");
                if (openRe.Regex is not null && closeRe.Regex is not null)
                    _onEnterBrackets.Add((openRe, closeRe));
            }
        }

        var bracketPieces = new List<string>();

        foreach (var (open, close) in config.Brackets)
        {
            if (open.Length == 0 || close.Length == 0)
                continue;

            foreach (var piece in new[] { open, close })
            {
                var wordy = piece.All(c => IsWordChar(c) || c == ' ');
                var escaped = EscapeRegex(piece);
                bracketPieces.Add(wordy ? $"\\b{escaped}\\b" : escaped);
            }
        }

        if (bracketPieces.Count > 0)
            _bracketRegex = new Pattern($"({string.Join(")|(", bracketPieces)})", "i");

        _autoCloseBeforeQuotes = config.AutoCloseBefore ?? DefaultAutocloseBeforeQuotes;
        _autoCloseBeforeBrackets = config.AutoCloseBefore ?? DefaultAutocloseBeforeBrackets;
        BlockCommentStart = config.Comments.BlockComment?.Open;
    }

    public LanguageConfiguration Config => Context.Config;

    /// <summary>Monaco <c>strings.escapeRegExpCharacters</c>.</summary>
    private static string EscapeRegex(string s)
    {
        var result = "";

        foreach (var c in s)
        {
            if ("\\{}*+?|^$.[]()".Contains(c))
                result += '\\';
            result += c;
        }

        return result;
    }

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private static char? LastChar(string s) => s.Length > 0 ? s[^1] : null;

    private static char? FirstChar(string s) => s.Length > 0 ? s[0] : null;

    public static bool IsQuote(string ch) => ch is "'" or "\"" or "`";

    public IEnumerable<ResolvedAutoClosingPair> PairsOpenByEnd(string ch)
    {
        char? key = ch.Length == 1 ? ch[0] : null;

        return AutoClosingPairs.Where(p => key is not null && LastChar(p.Open) == key);
    }

    public IEnumerable<ResolvedAutoClosingPair> PairsOpenByStart(char c) =>
        AutoClosingPairs.Where(p => FirstChar(p.Open) == c);

    public IEnumerable<ResolvedAutoClosingPair> PairsCloseByStart(char c) =>
        AutoClosingPairs.Where(p => FirstChar(p.Close) == c);

    public IEnumerable<ResolvedAutoClosingPair> PairsCloseByEnd(char c) =>
        AutoClosingPairs.Where(p => LastChar(p.Close) == c);

    public bool HasSingleCharClose(string ch) =>
        AutoClosingPairs.Any(p => p.OpenLen == 1 && p.CloseLen == 1 && p.Close == ch);

    public bool ShouldAutoCloseBefore(AutoClosingStrategy strategy, bool forQuotes, char ch) => strategy switch
    {
        AutoClosingStrategy.BeforeWhitespace => ch == ' ' || ch == '\t',
        AutoClosingStrategy.LanguageDefined => (forQuotes ? _autoCloseBeforeQuotes : _autoCloseBeforeBrackets).Contains(ch),
        AutoClosingStrategy.Always => true,
        _ => false,
    };

    public string? SurroundingClose(string open) =>
        SurroundingPairs.Where(p => p.Open == open).Select(p => (string?)p.Close).FirstOrDefault();

    /// <summary>The token type of the character at UTF-16 <paramref name="index"/> of <paramref name="row"/>.</summary>
    public StandardTokenType CharType(int row, int index) =>
        Context.TokenTypeAt(new TextPosition(row, index + 1));

    /// <summary>Whether brackets at <paramref name="p"/> should be ignored (in a string, comment or regex).</summary>
    public bool IsSkippable(TextPosition p) => CharType(p.Row, p.Column).IgnoresBrackets();

    public StandardTokenType TokenBefore(ICursorModel model, int row, int c)
    {
        var len = model.LineMaxColumn(row);

        if (len == 0)
            return StandardTokenType.Other;

        return CharType(row, Math.Min(Math.Max(c - 1, 0), len - 1));
    }

    public StandardTokenType TokenAt(ICursorModel model, int row, int c)
    {
        var len = model.LineMaxColumn(row);

        if (len == 0)
            return StandardTokenType.Other;

        return CharType(row, Math.Min(c, len - 1));
    }

    public StandardTokenType TokenTypeIfInserting(ICursorModel model, int row, int c, char ch)
    {
        if (Context.TokenTypeIfInserting is { } f)
            return f(new TextPosition(row, c), ch);
        var len = model.LineMaxColumn(row);
        StandardTokenType? before = c > 0 ? CharType(row, c - 1) : null;
        StandardTokenType? after = c < len ? CharType(row, c) : null;

        if (before is { } b && after is { } a && a == b)
            return a;
        if (before is { } b2 && after is null)
            return b2;

        return StandardTokenType.Other;
    }

    /// <summary>The text of <paramref name="row"/> between columns, with brackets removed from strings and comments.</summary>
    public string Processed(ICursorModel model, int row, int from, int to)
    {
        var line = CursorModelHelpers.LineUnits(model, row);
        to = Math.Min(to, line.Length);
        from = Math.Min(from, to);
        var regex = _bracketRegex?.Regex;

        if (regex is null)
            return Strings.Utf16Slice(line, from, to);
        var result = "";
        var start = from;

        while (start < to)
        {
            var token = CharType(row, start);
            var end = start + 1;
            while (end < to && CharType(row, end) == token)
                end++;
            var text = Strings.Utf16Slice(line, start, end);
            result += token.IgnoresBrackets() ? regex.Replace(text, "") : text;
            start = end;
        }

        return result;
    }

    public string ProcessedLine(ICursorModel model, int row) => Processed(model, row, 0, int.MaxValue);

    public bool HasIndentationRules() => Config.IndentationRules is not null;

    public bool ShouldIncrease(string text) =>
        Config.IndentationRules?.IncreaseIndentPattern.IsMatch(text) ?? false;

    public bool ShouldDecrease(string text) =>
        Config.IndentationRules?.DecreaseIndentPattern.IsMatch(text) ?? false;

    public bool ShouldIndentNextLine(string text) =>
        Config.IndentationRules?.IndentNextLinePattern?.IsMatch(text) ?? false;

    public bool ShouldIgnore(string text) =>
        Config.IndentationRules?.UnIndentedLinePattern?.IsMatch(text) ?? false;

    /// <summary>Monaco <c>OnEnterSupport.onEnter</c>.</summary>
    public EnterResult? OnEnter(
        AutoIndent autoIndent,
        string previousLineText,
        string beforeEnterText,
        string afterEnterText
    )
    {
        if (_onEnterBrackets is null)
            return null;

        if (autoIndent >= AutoIndent.Advanced)
        {
            foreach (var rule in Config.OnEnterRules)
            {
                var matches = rule.BeforeText.IsMatch(beforeEnterText)
                              && (rule.AfterText is null || rule.AfterText.IsMatch(afterEnterText))
                              && (rule.PreviousLineText is null || rule.PreviousLineText.IsMatch(previousLineText));

                if (matches)
                    return new EnterResult(rule.Action.Indent, rule.Action.AppendText, rule.Action.RemoveText);
            }
        }

        if (autoIndent >= AutoIndent.Brackets && beforeEnterText.Length > 0 && afterEnterText.Length > 0)
        {
            foreach (var (open, close) in _onEnterBrackets)
            {
                if (open.IsMatch(beforeEnterText) && close.IsMatch(afterEnterText))
                    return new EnterResult(IndentAction.IndentOutdent, null, null);
            }
        }

        if (autoIndent >= AutoIndent.Brackets && beforeEnterText.Length > 0)
        {
            foreach (var (open, _) in _onEnterBrackets)
            {
                if (open.IsMatch(beforeEnterText))
                    return new EnterResult(IndentAction.Indent, null, null);
            }
        }

        return null;
    }
}

internal sealed record EnterResult(IndentAction IndentAction, string? AppendText, int? RemoveText);

internal sealed record CompleteEnterAction(IndentAction IndentAction, string AppendText, string Indentation);

/// <summary>Indentation and enter helpers shared with the typing operations.</summary>
internal static class LanguageIndentation
{
    /// <summary>Monaco <c>shiftIndent(config, indentation)</c>.</summary>
    public static string ShiftIndent(CursorConfig config, string indentation) =>
        Typing.ShiftIndent(indentation, indentation.Length, config.TabSize, config.IndentSize, config.InsertSpaces, false);

    /// <summary>Monaco <c>unshiftIndent(config, indentation)</c>.</summary>
    public static string UnshiftIndent(CursorConfig config, string indentation) =>
        Typing.ShiftIndent(indentation, indentation.Length, config.TabSize, config.IndentSize, config.InsertSpaces, true);

    /// <summary>JavaScript <c>/^\s*$/</c>.</summary>
    public static bool IsBlank(string s) => s.All(char.IsWhiteSpace);

    /// <summary>Monaco <c>getIndentationAtPosition</c>.</summary>
    public static string IndentationAtPosition(ICursorModel model, TextPosition p)
    {
        var line = model.LineContent(p.Row);

        return Strings.Utf16Prefix(Strings.LeadingWhitespace(line), p.Column);
    }

    private static string RemoveSuffixUnits(string s, int remove)
    {
        var len = s.Length;

        return Strings.Utf16Prefix(s, Math.Max(len - remove, 0));
    }

    /// <summary>Monaco <c>IVirtualModel</c>: the model, optionally with one 1-based line replaced.</summary>
    private sealed class VirtualModel(ICursorModel model, LanguageSupport lang, (int LineNumber, string Text)? replaced)
    {
        public ICursorModel Model { get; } = model;
        public LanguageSupport Lang { get; } = lang;
        public (int LineNumber, string Text)? Replaced { get; } = replaced;

        public string Line(int lineNumber) =>
            Replaced is { } r && r.LineNumber == lineNumber ? r.Text : Model.LineContent(lineNumber - 1);

        public string Processed(int lineNumber) =>
            Replaced is { } r && r.LineNumber == lineNumber ? r.Text : Lang.ProcessedLine(Model, lineNumber - 1);

        public bool ShouldIncrease(int lineNumber) => Lang.ShouldIncrease(Processed(lineNumber));
        public bool ShouldDecrease(int lineNumber) => Lang.ShouldDecrease(Processed(lineNumber));
        public bool ShouldIndentNextLine(int lineNumber) => Lang.ShouldIndentNextLine(Processed(lineNumber));
        public bool ShouldIgnore(int lineNumber) => Lang.ShouldIgnore(Processed(lineNumber));
    }

    private sealed record InheritIndent(string Indentation, IndentAction? Action);

    private static int? PrecedingValidLine(VirtualModel vm, int lineNumber)
    {
        for (var last = lineNumber - 1; last >= 1; last--)
        {
            var text = vm.Line(last);

            if (!(vm.ShouldIgnore(last) || IsBlank(text)))
                return last;
        }

        return null;
    }

    private static InheritIndent? InheritIndentForLine(
        AutoIndent autoIndent,
        VirtualModel vm,
        int lineNumber,
        bool honorIntentionalIndent
    )
    {
        if (autoIndent < AutoIndent.Full || !vm.Lang.HasIndentationRules())
            return null;
        static InheritIndent None(string indentation) => new(indentation, null);

        if (lineNumber <= 1)
            return None("");

        for (var prior = lineNumber - 1; prior >= 1; prior--)
        {
            if (vm.Line(prior).Length > 0)
                break;

            if (prior == 1)
                return None("");
        }

        var preceding = PrecedingValidLine(vm, lineNumber);

        if (preceding is null)
            return null;
        var pred = preceding.Value;
        string Lw(int n) => Strings.LeadingWhitespace(vm.Line(n));

        if (vm.ShouldIncrease(pred) || vm.ShouldIndentNextLine(pred))
            return new InheritIndent(Lw(pred), IndentAction.Indent);
        if (vm.ShouldDecrease(pred))
            return None(Lw(pred));
        if (pred == 1)
            return None(Lw(1));
        var previous = pred - 1;
        var previousText = vm.Line(previous);
        var increaseOrDecrease = vm.Lang.ShouldIncrease(previousText) || vm.Lang.ShouldDecrease(previousText);

        if (!increaseOrDecrease && vm.Lang.ShouldIndentNextLine(previousText))
        {
            var stop = 0;

            for (var i = previous - 1; i >= 1; i--)
            {
                if (!vm.ShouldIndentNextLine(i))
                {
                    stop = i;

                    break;
                }
            }

            return None(Lw(stop + 1));
        }

        if (honorIntentionalIndent)
            return None(Lw(pred));

        for (var i = pred; i >= 1; i--)
        {
            if (vm.ShouldIncrease(i))
                return new InheritIndent(Lw(i), IndentAction.Indent);
            if (vm.ShouldIndentNextLine(i))
                return None(Lw(1));
            if (vm.ShouldDecrease(i))
                return None(Lw(i));
        }

        return None(Lw(1));
    }

    private static (string Before, string After) ProcessedAround(
        LanguageSupport lang,
        ICursorModel model,
        TextRange range
    )
    {
        var before = lang.Processed(model, range.Start.Row, 0, range.Start.Column);
        var afterPosition = range.End;
        var after = lang.Processed(model, afterPosition.Row, afterPosition.Column, int.MaxValue);

        return (before, after);
    }

    /// <summary>Monaco <c>getEnterAction</c>.</summary>
    public static CompleteEnterAction? EnterAction(
        AutoIndent autoIndent,
        LanguageSupport lang,
        ICursorModel model,
        TextRange range
    )
    {
        var previousLineText = range.Start.Row == 0 ? "" : lang.ProcessedLine(model, range.Start.Row - 1);
        var (before, after) = ProcessedAround(lang, model, range);
        var result = lang.OnEnter(autoIndent, previousLineText, before, after);

        if (result is null)
            return null;
        var indentAction = result.IndentAction;
        string appendText;

        if (string.IsNullOrEmpty(result.AppendText))
        {
            appendText = indentAction is IndentAction.Indent or IndentAction.IndentOutdent ? "\t" : "";
        }
        else
        {
            appendText = indentAction == IndentAction.Indent ? "\t" + result.AppendText : result.AppendText;
        }

        var indentation = IndentationAtPosition(model, range.Start);
        if (result.RemoveText is > 0 and var remove)
            indentation = RemoveSuffixUnits(indentation, remove);

        return new CompleteEnterAction(indentAction, appendText, indentation);
    }

    /// <summary>Monaco <c>getIndentForEnter</c>.</summary>
    public static (string Before, string After)? IndentForEnter(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        TextRange range
    )
    {
        if (config.AutoIndent < AutoIndent.Full || !lang.HasIndentationRules())
            return null;
        var (before, after) = ProcessedAround(lang, model, range);
        var beforeEnterIndent = Strings.LeadingWhitespace(before);
        var vm = new VirtualModel(model, lang, (range.Start.Row + 1, before));
        var afterEnterAction = InheritIndentForLine(config.AutoIndent, vm, range.Start.Row + 2, true);

        if (afterEnterAction is null)
            return (beforeEnterIndent, beforeEnterIndent);
        var afterEnterIndent = afterEnterAction.Indentation;
        if (afterEnterAction.Action == IndentAction.Indent)
            afterEnterIndent = ShiftIndent(config, afterEnterIndent);
        if (lang.ShouldDecrease(after))
            afterEnterIndent = UnshiftIndent(config, afterEnterIndent);

        return (beforeEnterIndent, afterEnterIndent);
    }

    /// <summary>Monaco <c>getIndentActionForType</c>.</summary>
    public static string? IndentActionForType(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        TextRange range,
        string ch
    )
    {
        if (config.AutoIndent < AutoIndent.Full || !lang.HasIndentationRules())
            return null;
        var (before, after) = ProcessedAround(lang, model, range);
        var textAroundRange = before + after;
        var textAroundRangeWithCharacter = before + ch + after;
        var vm = new VirtualModel(model, lang, null);

        if (!lang.ShouldDecrease(textAroundRange) && lang.ShouldDecrease(textAroundRangeWithCharacter))
        {
            var r = InheritIndentForLine(config.AutoIndent, vm, range.Start.Row + 1, false);

            if (r is null)
                return null;
            var indentation = r.Indentation;
            if (r.Action != IndentAction.Indent)
                indentation = UnshiftIndent(config, indentation);

            return indentation;
        }

        if (range.Start == range.End && range.Start.Row > 0)
        {
            var previousLine = model.LineContent(range.Start.Row - 1);

            if (lang.ShouldIndentNextLine(previousLine) && lang.ShouldIncrease(textAroundRangeWithCharacter))
            {
                var inherited = InheritIndentForLine(config.AutoIndent, vm, range.Start.Row + 1, false);

                if (inherited is not null)
                {
                    var currentLine = model.LineContent(range.Start.Row);
                    var actualCurrentIndentation = Strings.LeadingWhitespace(currentLine);
                    var inferredCurrentIndentation = ShiftIndent(config, inherited.Indentation);
                    var inferredEqualsActual = inferredCurrentIndentation == actualCurrentIndentation;
                    var onlyWhitespaceAround = IsBlank(textAroundRange);
                    var autoClosingPairExists = lang.PairsOpenByEnd(ch).Any();

                    if (inferredEqualsActual && autoClosingPairExists && onlyWhitespaceAround)
                        return inherited.Indentation;
                }
            }
        }

        return null;
    }

    /// <summary>Monaco <c>TabOperation._goodIndentForLine</c> (0-based row).</summary>
    public static string? GoodIndentForLine(
        CursorConfig config,
        LanguageSupport lang,
        ICursorModel model,
        int row
    )
    {
        IndentAction? action = null;
        var indentation = "";
        var vm = new VirtualModel(model, lang, null);
        var expected = InheritIndentForLine(config.AutoIndent, vm, row + 1, false);

        if (expected is not null)
        {
            action = expected.Action;
            indentation = expected.Indentation;
        }
        else if (row > 0)
        {
            bool UnitsBlank(int r) => Strings.LastNonWhitespaceIndex(CursorModelHelpers.LineUnits(model, r), null) is null;
            int? lastRow = null;

            for (var r = row - 1; r >= 0; r--)
            {
                if (!UnitsBlank(r))
                {
                    lastRow = r;

                    break;
                }
            }

            if (lastRow is null)
                return null;
            var maxColumn = model.LineMaxColumn(lastRow.Value);
            var at = new TextPosition(lastRow.Value, maxColumn);
            var enter = EnterAction(config.AutoIndent, lang, model, new TextRange(at, at));
            if (enter is not null)
                indentation = enter.Indentation + enter.AppendText;
        }

        if (action is { } a)
        {
            if (a == IndentAction.Indent)
                indentation = ShiftIndent(config, indentation);
            if (a == IndentAction.Outdent)
                indentation = UnshiftIndent(config, indentation);
            indentation = config.NormalizeIndentation(indentation);
        }

        return indentation.Length > 0 ? indentation : null;
    }

    /// <summary>Monaco <c>BracketElectricCharacterSupport.getElectricCharacters</c>.</summary>
    public static bool IsElectricCharacter(LanguageSupport lang, string ch) =>
        lang.Config.Brackets
            .Where(b => b.Open.Length > 0 && b.Close.Length > 0)
            .Any(b => b.Close[^1].ToString() == ch);

    /// <summary>Monaco <c>BracketElectricCharacterSupport.onElectricCharacter</c>.</summary>
    public static string? OnElectricCharacter(
        LanguageSupport lang,
        ICursorModel model,
        string ch,
        TextPosition position
    )
    {
        var brackets = lang.Config.Brackets
            .Where(b => b.Open.Length > 0 && b.Close.Length > 0)
            .Select(b => (b.Open.ToLowerInvariant(), b.Close.ToLowerInvariant()))
            .ToList();

        if (brackets.Count == 0)
            return null;
        if (lang.TokenAt(model, position.Row, position.Column).IgnoresBrackets())
            return null;
        var line = model.LineContent(position.Row);
        var text = (Strings.Utf16Prefix(line, position.Column) + ch).ToLowerInvariant();
        var pieces = new List<(string Piece, bool IsOpen)>();

        foreach (var (open, close) in brackets)
        {
            pieces.Add((open, true));
            pieces.Add((close, false));
        }

        var found = false;
        var start = 0;
        var bracket = "";
        var isOpen = false;

        for (var end = text.Length; end >= 1 && !found; end--)
        {
            var best = -1;

            for (var i = 0; i < pieces.Count; i++)
            {
                if (text.AsSpan(0, end).EndsWith(pieces[i].Piece)
                    && (best < 0 || pieces[i].Piece.Length >= pieces[best].Piece.Length))
                    best = i;
            }

            if (best >= 0)
            {
                start = end - pieces[best].Piece.Length;
                bracket = pieces[best].Piece;
                isOpen = pieces[best].IsOpen;
                found = true;
            }
        }

        if (!found || isOpen)
            return null;
        var textBeforeBracket = text[..start];

        if (!IsBlank(textBeforeBracket))
            return null;

        return bracket;
    }
}
