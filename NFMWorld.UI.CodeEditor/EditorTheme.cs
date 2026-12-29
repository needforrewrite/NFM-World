using System.Globalization;
using System.Text.Json;
using Maxine.Extensions.Mathematics;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Editor chrome colors, named after the VS Code color keys they come from.</summary>
public sealed class EditorColors
{
    public Color Background { get; private set; }
    public Color Foreground { get; private set; }
    public Color LineNumber { get; private set; }
    public Color ActiveLineNumber { get; private set; }
    public Color? LineHighlightBackground { get; private set; }
    public Color? LineHighlightBorder { get; private set; }
    public Color SelectionBackground { get; private set; }
    public Color InactiveSelectionBackground { get; private set; }
    public Color Cursor { get; private set; }
    public Color GutterBackground { get; private set; }
    public Color ScrollbarSlider { get; private set; }
    public Color ScrollbarSliderHover { get; private set; }
    public Color ScrollbarSliderActive { get; private set; }
    public Color ScrollbarShadow { get; private set; }
    public Color ImeUnderline { get; private set; }
    public Color FindMatchBackground { get; private set; }
    public Color FindMatchHighlightBackground { get; private set; }
    public Color FindMatchOverview { get; private set; }
    public Color WidgetBackground { get; private set; }
    public Color WidgetForeground { get; private set; }
    public Color WidgetBorder { get; private set; }
    public Color InputBackground { get; private set; }
    public Color InputOptionActiveBackground { get; private set; }
    public Color InputOptionActiveBorder { get; private set; }
    public Color BracketMatchBackground { get; private set; }
    public Color BracketMatchBorder { get; private set; }
    public Color? MinimapBackground { get; private set; }
    public Color MinimapSlider { get; private set; }
    public Color MinimapSliderHover { get; private set; }
    public Color? StickyScrollBackground { get; private set; }

    private EditorColors()
    {
    }

    public EditorColors Clone() => (EditorColors)MemberwiseClone();

    private static Color Rgb(uint rgb) =>
        new((int)(rgb >> 16) & 0xFF, (int)(rgb >> 8) & 0xFF, (int)rgb & 0xFF);

    private static Color Rgba(uint rgba) =>
        new((int)(rgba >> 24) & 0xFF, (int)(rgba >> 16) & 0xFF, (int)(rgba >> 8) & 0xFF, (int)rgba & 0xFF);

    /// <summary>Monaco <c>vs-dark</c>.</summary>
    public static EditorColors VsDark() => new()
    {
        Background = Rgb(0x1e1e1e),
        Foreground = Rgb(0xd4d4d4),
        LineNumber = Rgb(0x858585),
        ActiveLineNumber = Rgb(0xc6c6c6),
        LineHighlightBackground = null,
        LineHighlightBorder = Rgb(0x282828),
        SelectionBackground = Rgb(0x264f78),
        InactiveSelectionBackground = Rgb(0x3a3d41),
        Cursor = Rgb(0xaeafad),
        GutterBackground = Rgb(0x1e1e1e),
        ScrollbarSlider = Rgba(0x79797966),
        ScrollbarSliderHover = Rgba(0x646464b3),
        ScrollbarSliderActive = Rgba(0xbfbfbf66),
        ScrollbarShadow = Rgb(0x000000),
        ImeUnderline = Rgb(0xd4d4d4),
        FindMatchBackground = Rgb(0x515c6a),
        FindMatchHighlightBackground = Rgba(0xea5c0055),
        FindMatchOverview = Rgba(0xd186167e),
        WidgetBackground = Rgb(0x252526),
        WidgetForeground = Rgb(0xcccccc),
        WidgetBorder = Rgb(0x454545),
        InputBackground = Rgb(0x3c3c3c),
        InputOptionActiveBackground = Rgba(0x007fd466),
        InputOptionActiveBorder = Rgb(0x007acc),
        BracketMatchBackground = Rgba(0x0064001a),
        BracketMatchBorder = Rgb(0x888888),
        MinimapBackground = null,
        MinimapSlider = Rgba(0x79797933),
        MinimapSliderHover = Rgba(0x64646459),
        StickyScrollBackground = null,
    };

    /// <summary>Monaco <c>vs</c>.</summary>
    public static EditorColors Vs() => new()
    {
        Background = Rgb(0xfffffe),
        Foreground = Rgb(0x000000),
        LineNumber = Rgb(0x237893),
        ActiveLineNumber = Rgb(0x0b216f),
        LineHighlightBackground = null,
        LineHighlightBorder = Rgb(0xeeeeee),
        SelectionBackground = Rgb(0xadd6ff),
        InactiveSelectionBackground = Rgb(0xe5ebf1),
        Cursor = Rgb(0x000000),
        GutterBackground = Rgb(0xfffffe),
        ScrollbarSlider = Rgba(0x64646466),
        ScrollbarSliderHover = Rgba(0x646464b3),
        ScrollbarSliderActive = Rgba(0x00000099),
        ScrollbarShadow = Rgb(0xdddddd),
        ImeUnderline = Rgb(0x000000),
        FindMatchBackground = Rgb(0xa8ac94),
        FindMatchHighlightBackground = Rgba(0xea5c0055),
        FindMatchOverview = Rgba(0xd186167e),
        WidgetBackground = Rgb(0xf3f3f3),
        WidgetForeground = Rgb(0x616161),
        WidgetBorder = Rgb(0xc8c8c8),
        InputBackground = Rgb(0xffffff),
        InputOptionActiveBackground = Rgba(0x007fd433),
        InputOptionActiveBorder = Rgb(0x007acc),
        BracketMatchBackground = Rgba(0x0064001a),
        BracketMatchBorder = Rgb(0xb9b9b9),
        MinimapBackground = null,
        MinimapSlider = Rgba(0x79797933),
        MinimapSliderHover = Rgba(0x64646459),
        StickyScrollBackground = null,
    };

    /// <summary>Applies VS Code workbench color keys such as <c>editor.background</c>.</summary>
    internal void ApplyVsCodeColors(IReadOnlyDictionary<string, string> colors)
    {
        Color? Get(string key) => colors.TryGetValue(key, out var value) ? ParseHexColor(value) : null;

        var previousBackground = Background;
        if (Get("editor.background") is { } background)
            Background = background;
        if (Get("editor.foreground") is { } foreground)
            Foreground = foreground;
        if (Get("editorLineNumber.foreground") is { } lineNumber)
            LineNumber = lineNumber;
        if (Get("editorLineNumber.activeForeground") is { } activeLineNumber)
            ActiveLineNumber = activeLineNumber;
        if (Get("editor.selectionBackground") is { } selection)
            SelectionBackground = selection;
        if (Get("editor.inactiveSelectionBackground") is { } inactiveSelection)
            InactiveSelectionBackground = inactiveSelection;
        if (Get("editorCursor.foreground") is { } cursor)
            Cursor = cursor;
        if (Get("scrollbarSlider.background") is { } slider)
            ScrollbarSlider = slider;
        if (Get("scrollbarSlider.hoverBackground") is { } sliderHover)
            ScrollbarSliderHover = sliderHover;
        if (Get("scrollbarSlider.activeBackground") is { } sliderActive)
            ScrollbarSliderActive = sliderActive;
        if (Get("scrollbar.shadow") is { } shadow)
            ScrollbarShadow = shadow;
        if (Get("editor.findMatchBackground") is { } findMatch)
            FindMatchBackground = findMatch;
        if (Get("editor.findMatchHighlightBackground") is { } findHighlight)
            FindMatchHighlightBackground = findHighlight;
        if (Get("editorOverviewRuler.findMatchForeground") is { } findOverview)
            FindMatchOverview = findOverview;
        if (Get("editorWidget.background") is { } widgetBackground)
            WidgetBackground = widgetBackground;
        if (Get("editorWidget.foreground") is { } widgetForeground)
            WidgetForeground = widgetForeground;
        if (Get("editorWidget.border") is { } widgetBorder)
            WidgetBorder = widgetBorder;
        if (Get("input.background") is { } inputBackground)
            InputBackground = inputBackground;
        if (Get("inputOption.activeBackground") is { } optionBackground)
            InputOptionActiveBackground = optionBackground;
        if (Get("inputOption.activeBorder") is { } optionBorder)
            InputOptionActiveBorder = optionBorder;
        if (Get("editorBracketMatch.background") is { } bracketBackground)
            BracketMatchBackground = bracketBackground;
        if (Get("editorBracketMatch.border") is { } bracketBorder)
            BracketMatchBorder = bracketBorder;
        if (Get("minimapSlider.background") is { } minimapSlider)
            MinimapSlider = minimapSlider;
        if (Get("minimapSlider.hoverBackground") is { } minimapSliderHover)
            MinimapSliderHover = minimapSliderHover;
        if (Get("minimap.background") is { } minimapBackground)
            MinimapBackground = minimapBackground;
        if (Get("editorStickyScroll.background") is { } stickyScrollBackground)
            StickyScrollBackground = stickyScrollBackground;
        if (Get("editorGutter.background") is { } gutter)
            GutterBackground = gutter;
        else if (GutterBackground == previousBackground)
            GutterBackground = Background;
        if (Get("editor.lineHighlightBackground") is { } lineHighlight)
            LineHighlightBackground = lineHighlight;
        if (Get("editor.lineHighlightBorder") is { } lineHighlightBorder)
            LineHighlightBorder = lineHighlightBorder;
        else if (LineHighlightBackground is not null)
            LineHighlightBorder = null;
        ImeUnderline = Foreground;
    }

    /// <summary><c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
    public static Color? ParseHexColor(string value)
    {
        var trimmed = value.Trim();

        if (!trimmed.StartsWith('#'))
            return null;
        var hex = trimmed[1..];

        static string Expand(string s)
        {
            var chars = new char[s.Length * 2];

            for (var i = 0; i < s.Length; i++)
            {
                chars[i * 2] = s[i];
                chars[i * 2 + 1] = s[i];
            }

            return new string(chars);
        }

        var full = hex.Length switch
        {
            3 => Expand(hex) + "ff",
            4 => Expand(hex),
            6 => hex + "ff",
            8 => hex,
            _ => null,
        };

        if (full is null)
            return null;
        if (!uint.TryParse(full, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var packed))
            return null;

        return new Color(
            (int)(packed >> 24) & 0xFF,
            (int)(packed >> 16) & 0xFF,
            (int)(packed >> 8) & 0xFF,
            (int)packed & 0xFF
        );
    }
}

/// <summary>How a token is drawn.</summary>
public readonly record struct TokenStyle
{
    /// <summary>Text color; <c>null</c> uses the editor foreground.</summary>
    public Color? Foreground { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strikethrough { get; init; }

    internal static TokenStyle FromFontStyle(Color? foreground, string? fontStyle)
    {
        fontStyle ??= "";

        return new TokenStyle
        {
            Foreground = foreground,
            Bold = fontStyle.Contains("bold"),
            Italic = fontStyle.Contains("italic"),
            Underline = fontStyle.Contains("underline"),
            Strikethrough = fontStyle.Contains("strikethrough"),
        };
    }
}

/// <summary>The vocabulary a <see cref="TokenRule"/> selector uses.</summary>
public enum RuleKind
{
    /// <summary>Selector is a Monarch token name.</summary>
    Monaco,
    /// <summary>Selector is a TextMate scope.</summary>
    TextMate,
}

/// <summary>A theme rule: tokens matching <see cref="Selector"/> get <see cref="Style"/>.</summary>
public sealed record TokenRule(RuleKind Kind, string Selector, TokenStyle Style);

/// <summary>Whether a theme is light or dark.</summary>
public enum ThemeKind
{
    Light,
    Dark,
}

/// <summary>Editor colors and token rules.</summary>
public sealed class EditorTheme
{
    private readonly Dictionary<string, TokenStyle> _cache = [];

    public string Name { get; }
    public ThemeKind Kind { get; }
    public EditorColors Colors { get; }
    public IReadOnlyList<TokenRule> Rules { get; }

    public EditorTheme Clone() => new(Name, Kind, Colors.Clone(), Rules);

    public EditorTheme(string name, ThemeKind kind, EditorColors colors, IEnumerable<TokenRule> rules)
    {
        Name = name;
        Kind = kind;
        Colors = colors;
        Rules = rules.ToArray();
    }

    /// <summary>Monaco's <c>vs-dark</c>.</summary>
    public static EditorTheme VsDark() => new(
        "vs-dark",
        ThemeKind.Dark,
        EditorColors.VsDark(),
        MonacoRules(
            ("invalid", "f44747", null),
            ("emphasis", "", "italic"),
            ("strong", "", "bold"),
            ("variable", "74B0DF", null),
            ("variable.predefined", "4864AA", null),
            ("variable.parameter", "9CDCFE", null),
            ("constant", "569CD6", null),
            ("comment", "608B4E", null),
            ("number", "B5CEA8", null),
            ("number.hex", "5BB498", null),
            ("regexp", "B46695", null),
            ("annotation", "cc6666", null),
            ("type", "3DC9B0", null),
            ("delimiter", "DCDCDC", null),
            ("delimiter.html", "808080", null),
            ("delimiter.xml", "808080", null),
            ("tag", "569CD6", null),
            ("meta.tag", "CE9178", null),
            ("metatag", "DD6A6F", null),
            ("key", "9CDCFE", null),
            ("string.key.json", "9CDCFE", null),
            ("string.value.json", "CE9178", null),
            ("attribute.name", "9CDCFE", null),
            ("attribute.value", "CE9178", null),
            ("string", "CE9178", null),
            ("keyword", "569CD6", null),
            ("keyword.flow", "C586C0", null),
            ("keyword.json", "CE9178", null)
        )
    );

    /// <summary>Monaco's <c>vs</c>.</summary>
    public static EditorTheme Vs() => new(
        "vs",
        ThemeKind.Light,
        EditorColors.Vs(),
        MonacoRules(
            ("invalid", "cd3131", null),
            ("emphasis", "", "italic"),
            ("strong", "", "bold"),
            ("variable", "001188", null),
            ("variable.predefined", "4864AA", null),
            ("constant", "dd0000", null),
            ("comment", "008000", null),
            ("number", "098658", null),
            ("number.hex", "3030c0", null),
            ("regexp", "800000", null),
            ("annotation", "808080", null),
            ("type", "008080", null),
            ("delimiter", "000000", null),
            ("delimiter.html", "383838", null),
            ("delimiter.xml", "0000FF", null),
            ("tag", "800000", null),
            ("metatag", "e00000", null),
            ("key", "863B00", null),
            ("string.key.json", "A31515", null),
            ("string.value.json", "0451A5", null),
            ("attribute.name", "FF0000", null),
            ("attribute.value", "0451A5", null),
            ("string", "A31515", null),
            ("keyword", "0000FF", null),
            ("keyword.json", "0451A5", null),
            ("keyword.flow", "AF00DB", null)
        )
    );

    private static IEnumerable<TokenRule> MonacoRules(params (string Token, string Color, string? FontStyle)[] rules) =>
        rules.Select(rule => new TokenRule(
                RuleKind.Monaco,
                rule.Token,
                TokenStyle.FromFontStyle(
                    rule.Color.Length == 0 ? null : EditorColors.ParseHexColor("#" + rule.Color),
                    rule.FontStyle
                )
            )
        );

    /// <summary>
    /// Monaco <c>defineTheme</c>: <paramref name="baseTheme"/> plus extra rules and VS Code color
    /// keys. With <paramref name="inherit"/> false the base's token rules are dropped.
    /// </summary>
    public static EditorTheme Define(
        string name,
        EditorTheme baseTheme,
        bool inherit,
        IEnumerable<TokenRule> rules,
        IReadOnlyDictionary<string, string> colors
    )
    {
        var allRules = inherit ? baseTheme.Rules.ToList() : [];
        allRules.AddRange(rules);
        var editorColors = baseTheme.Colors.Clone();
        editorColors.ApplyVsCodeColors(colors);

        return new EditorTheme(name, baseTheme.Kind, editorColors, allRules);
    }

    /// <summary>Loads a VS Code color theme (<c>colors</c> + <c>tokenColors</c>). An include is ignored.</summary>
    public static EditorTheme FromVsCodeJson(string json) => FromVsCodeJsonWithIncludes(json, _ => null);

    /// <summary>
    /// Loads a VS Code theme JSON, resolving <c>include</c> paths with <paramref name="resolve"/>.
    /// Included themes are applied first, so the including theme's colors and rules win.
    /// </summary>
    public static EditorTheme FromVsCodeJsonWithIncludes(string json, Func<string, string?> resolve)
    {
        var merged = new VsCodeTheme();
        LoadVsCodeTheme(json, resolve, 0, merged);
        ThemeKind kind;

        if (merged.Kind is "light" or "hcLight")
        {
            kind = ThemeKind.Light;
        }
        else if (merged.Kind is not null)
        {
            kind = ThemeKind.Dark;
        }
        else
        {
            var background = merged.Colors.TryGetValue("editor.background", out var bg)
                ? EditorColors.ParseHexColor(bg)
                : null;
            kind = background is { } color && color.GetBrightness() > 0.5f
                ? ThemeKind.Light
                : ThemeKind.Dark;
        }

        var colors = kind == ThemeKind.Light ? EditorColors.Vs() : EditorColors.VsDark();
        colors.ApplyVsCodeColors(merged.Colors);
        var rules = new List<TokenRule>();

        foreach (var tokenColor in merged.TokenColors)
        {
            var style = TokenStyle.FromFontStyle(
                tokenColor.Foreground is { } foreground ? EditorColors.ParseHexColor(foreground) : null,
                tokenColor.FontStyle
            );

            if (tokenColor.ScopeOne is null && tokenColor.ScopeMany is null)
                continue;
            IEnumerable<string> scopes = tokenColor.ScopeOne is { } one
                ? one.Split(',').Select(scope => scope.Trim())
                : tokenColor.ScopeMany!;

            foreach (var scope in scopes)
            {
                // Descendant selectors ("meta.embedded string") match on their last segment only.
                var parts = scope.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length == 0)
                    continue;
                rules.Add(new TokenRule(RuleKind.TextMate, parts[^1], style));
            }
        }

        return new EditorTheme(merged.Name ?? "VS Code theme", kind, colors, rules);
    }

    private sealed class VsCodeTheme
    {
        public string? Name;
        public string? Kind;
        public readonly Dictionary<string, string> Colors = new(StringComparer.Ordinal);
        public readonly List<TokenColor> TokenColors = [];
    }

    private sealed record TokenColor(string? ScopeOne, List<string>? ScopeMany, string? Foreground, string? FontStyle);

    private static void LoadVsCodeTheme(string json, Func<string, string?> resolve, int depth, VsCodeTheme merged)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("expected a JSON object");
        var name = OptionalString(root, "name");
        var kind = OptionalString(root, "type");
        var include = OptionalString(root, "include");
        if (depth < 8 && include is not null && resolve(include) is { } included)
            LoadVsCodeTheme(included, resolve, depth + 1, merged);
        if (name is not null)
            merged.Name = name;
        if (kind is not null)
            merged.Kind = kind;

        if (root.TryGetProperty("colors", out var colors) && colors.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in colors.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    merged.Colors[property.Name] = property.Value.GetString()!;
            }
        }

        if (root.TryGetProperty("tokenColors", out var tokenColors) && tokenColors.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in tokenColors.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                string? scopeOne = null;
                List<string>? scopeMany = null;

                if (item.TryGetProperty("scope", out var scope))
                {
                    if (scope.ValueKind == JsonValueKind.String)
                        scopeOne = scope.GetString();
                    else if (scope.ValueKind == JsonValueKind.Array)
                    {
                        scopeMany = [];

                        foreach (var entry in scope.EnumerateArray())
                        {
                            if (entry.ValueKind == JsonValueKind.String)
                                scopeMany.Add(entry.GetString()!);
                        }
                    }
                }

                string? foreground = null;
                string? fontStyle = null;

                if (item.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
                {
                    foreground = OptionalString(settings, "foreground");
                    fontStyle = OptionalString(settings, "fontStyle");
                }

                merged.TokenColors.Add(new TokenColor(scopeOne, scopeMany, foreground, fontStyle));
            }
        }
    }

    private static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The style for a token or capture name; resolved lazily and cached.</summary>
    public TokenStyle StyleFor(string capture)
    {
        if (_cache.TryGetValue(capture, out var cached))
            return cached;
        var style = Resolve(capture);
        _cache[capture] = style;

        return style;
    }

    private TokenStyle Resolve(string capture)
    {
        foreach (var scope in TextmateScopesForCapture(capture))
        {
            if (BestMatch(Rules, RuleKind.TextMate, scope) is { } style)
                return style;
        }

        if (BestMatch(Rules, RuleKind.Monaco, capture) is { } monaco)
            return monaco;

        return default;
    }

    private static TokenStyle? BestMatch(IReadOnlyList<TokenRule> rules, RuleKind kind, string name)
    {
        TokenRule? best = null;

        foreach (var rule in rules)
        {
            if (rule.Kind != kind)
                continue;
            if (!SelectorMatches(rule.Selector, name))
                continue;
            if (best is null || rule.Selector.Length >= best.Selector.Length)
                best = rule;
        }

        return best?.Style;
    }

    private static bool SelectorMatches(string selector, string name) =>
        name == selector
        || (name.StartsWith(selector, StringComparison.Ordinal)
            && name.Length > selector.Length
            && name[selector.Length] == '.');

    /// <summary>Candidate TextMate scopes for a capture name, most specific first.</summary>
    public static IReadOnlyList<string> TextmateScopesForCapture(string capture)
    {
        var name = capture;

        while (true)
        {
            if (KnownScopes(name) is { } known)
                return known;
            var dot = name.LastIndexOf('.');

            if (dot <= 0)
                break;
            name = name[..dot];
        }

        return FallbackScopes(capture);
    }

    private static string[]? KnownScopes(string capture) => capture switch
    {
        "comment.documentation" or "comment.doc" => ["comment.block.documentation", "comment"],
        "string.special.key" => ["support.type.property-name.json", "support.type.property-name", "string"],
        "string.escape" or "escape" => ["constant.character.escape"],
        "string.regex" or "string.regexp" => ["string.regexp"],
        "string.special" or "string.special.symbol" => ["constant.other.symbol", "string"],
        "constant.builtin" or "boolean" => ["constant.language"],
        "keyword.operator" or "operator" => ["keyword.operator"],
        "keyword.control" or "keyword.return" or "keyword.conditional" or "keyword.repeat"
            or "conditional" or "repeat" or "keyword.exception" or "exception" => ["keyword.control"],
        "keyword.function" or "keyword.storage" or "keyword.type" => ["storage.type", "keyword"],
        "function.macro" => ["entity.name.function.macro", "entity.name.function"],
        "function.builtin" => ["support.function", "entity.name.function"],
        "function.method" or "function.method.call" or "function.call" => ["entity.name.function"],
        "type.builtin" => ["support.type.primitive", "support.type", "entity.name.type"],
        "variable.builtin" => ["variable.language"],
        "variable.parameter" => ["variable.parameter"],
        "variable.member" or "property" => ["variable.other.property", "support.type.property-name", "variable"],
        "text.title" or "markup.heading" => ["markup.heading", "entity.name.section"],
        "text.emphasis" or "markup.italic" => ["markup.italic"],
        "text.strong" or "markup.bold" => ["markup.bold"],
        "text.literal" or "markup.raw" => ["markup.inline.raw", "markup.raw"],
        "text.uri" or "markup.link.url" => ["markup.underline.link"],
        "text.reference" or "markup.link" => ["string.other.link", "markup.underline.link"],
        _ => null,
    };

    private static string[] FallbackScopes(string capture)
    {
        var dot = capture.IndexOf('.');
        var first = dot < 0 ? capture : capture[..dot];

        return first switch
        {
            "comment" => ["comment"],
            "string" or "character" => ["string"],
            "number" or "float" => ["constant.numeric"],
            "keyword" => ["keyword", "storage.type"],
            "function" => ["entity.name.function", "support.function"],
            "type" => ["entity.name.type", "support.type", "storage.type"],
            "constructor" => ["entity.name.type.class", "entity.name.type", "entity.name.function"],
            "variable" => ["variable.other.readwrite", "variable"],
            "constant" => ["variable.other.constant", "constant"],
            "attribute" => ["entity.other.attribute-name"],
            "tag" => ["entity.name.tag"],
            "label" => ["entity.name.label"],
            "namespace" or "module" => ["entity.name.namespace", "entity.name.type.module"],
            "punctuation" => ["punctuation"],
            "embedded" => ["meta.embedded"],
            _ => [],
        };
    }
}
