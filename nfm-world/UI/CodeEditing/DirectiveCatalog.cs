using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>Which code language a directive belongs to.</summary>
public enum DirectiveScope
{
    Stage,
    Rad,
}

/// <summary>How a directive argument is parsed.</summary>
public enum ParameterKind
{
    Int,
    Float,
    Text,
}

/// <summary>A named directive parameter.</summary>
public sealed record Parameter(string Name, ParameterKind Kind)
{
    public bool Optional { get; init; }
    public bool Repeated { get; init; }

    public string Display()
    {
        var kind = Kind switch
        {
            ParameterKind.Int => "int",
            ParameterKind.Float => "float",
            _ => "text",
        };
        var name = Name + (Optional ? "?" : "");

        return Repeated ? $"{name}: {kind}..." : $"{name}: {kind}";
    }
}

/// <summary>One accepted spelling of a directive's arguments.</summary>
public sealed record DirectiveForm(IReadOnlyList<Parameter> Parameters, int MinArgs)
{
    /// <summary>When set, the form is written as this literal instead of parameters, e.g. <c>false</c>.</summary>
    public string? Literal { get; init; }
    public string? Summary { get; init; }
    internal DirectiveValidator? Validator { get; init; }

    public string FormatSignature(string name) =>
        Literal is not null ? $"{name}({Literal})"
        : Parameters.Count == 0 ? $"{name}()"
        : $"{name}({string.Join(", ", Parameters.Select(parameter => parameter.Display()))})";
}

internal delegate string? DirectiveValidator(IReadOnlyList<string> args);

/// <summary>A stage or <c>.rad</c> directive: its signature, summary and argument rules.</summary>
public sealed record Directive(
    string Name,
    IReadOnlyList<Parameter> Parameters,
    string Summary,
    int MinArgs,
    DirectiveScope Scope)
{
    /// <summary>Extra spellings beyond the primary parameter list (e.g. <c>polys(false)</c>).</summary>
    public IReadOnlyList<DirectiveForm> Alternatives { get; init; } = [];
    internal DirectiveValidator? Validator { get; init; }

    public string Signature => FormatSignature(Parameters);

    public IEnumerable<DirectiveForm> Forms
    {
        get
        {
            yield return new DirectiveForm(Parameters, MinArgs) { Validator = Validator };

            foreach (var alternative in Alternatives)
                yield return alternative;
        }
    }

    public string FormatSignature(IReadOnlyList<Parameter> parameters) =>
        parameters.Count == 0 ? $"{Name}()"
        : $"{Name}({string.Join(", ", parameters.Select(parameter => parameter.Display()))})";

    internal string? ValidateArguments(IReadOnlyList<string> args)
    {
        var primary = ValidateForm(Parameters, MinArgs, Validator, null, args);

        if (primary is null)
            return null;

        foreach (var alternative in Alternatives)
        {
            if (ValidateForm(
                alternative.Parameters,
                alternative.MinArgs,
                alternative.Validator,
                alternative.Literal,
                args
            ) is null)
                return null;
        }

        return primary;
    }

    private static string? ValidateForm(
        IReadOnlyList<Parameter> parameters,
        int minArgs,
        DirectiveValidator? validator,
        string? literal,
        IReadOnlyList<string> args
    )
    {
        if (literal is not null)
        {
            return args.Count >= 1 && args[0].Trim().Equals(literal, StringComparison.OrdinalIgnoreCase)
                ? null
                : $"expected '{literal}'";
        }

        if (validator is not null)
            return validator(args);

        return DirectiveCatalog.StandardValidator(parameters, minArgs)(args);
    }
}

/// <summary>The known stage and <c>.rad</c> directives.</summary>
public sealed class DirectiveCatalog
{
    private readonly Dictionary<string, Directive> _byName;

    private DirectiveCatalog(DirectiveScope scope, IReadOnlyList<Directive> directives)
    {
        Scope = scope;
        Directives = directives;
        _byName = new Dictionary<string, Directive>(directives.Count, StringComparer.Ordinal);
        foreach (var directive in directives)
            _byName[directive.Name] = directive;
    }

    public DirectiveScope Scope { get; }

    public IReadOnlyList<Directive> Directives { get; }

    public static DirectiveCatalog Stage { get; } = new(DirectiveScope.Stage, BuildStage());

    public static DirectiveCatalog Rad { get; } = new(DirectiveScope.Rad, BuildRad());

    public static DirectiveCatalog ForScope(DirectiveScope scope) => scope == DirectiveScope.Stage ? Stage : Rad;

    public bool TryGet(string name, [NotNullWhen(true)] out Directive? directive) =>
        _byName.TryGetValue(name, out directive);

    public Directive? Find(string name) => _byName.GetValueOrDefault(name);

    internal static bool IsNameStart(char c, DirectiveScope scope) => scope == DirectiveScope.Stage
        ? char.IsAsciiLetter(c) || c is '_' or '#'
        : char.IsAsciiLetter(c) || c is '_' || char.IsAsciiDigit(c);

    internal static bool IsNameChar(char c, DirectiveScope scope) => scope == DirectiveScope.Stage
        ? char.IsAsciiLetterOrDigit(c) || c is '_' or '#'
        : char.IsAsciiLetterOrDigit(c) || c is '_';

    internal static string[] SplitArguments(string body) =>
        body.Length == 0 ? [] : body.Split(',');

    internal static DirectiveValidator StandardValidator(IReadOnlyList<Parameter> parameters, int minArgs) => args =>
    {
        if (args.Count < minArgs)
            return TooFew(minArgs, args.Count);

        for (var i = 0; i < args.Count; i++)
        {
            Parameter? parameter;

            if (i < parameters.Count)
                parameter = parameters[i];
            else if (parameters.Count > 0 && parameters[^1].Repeated)
                parameter = parameters[^1];
            else
                return null;

            if (ValidateParameter(parameter, args[i], i) is { } error)
                return error;
        }

        return null;
    };

    private static string? ValidateParameter(Parameter parameter, string value, int index)
    {
        switch (parameter.Kind)
        {
            case ParameterKind.Int:

                return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                    ? null
                    : $"argument {index + 1} ({parameter.Name}) must be an integer, got '{value.Trim()}'";
            case ParameterKind.Float:

                return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                    ? null
                    : $"argument {index + 1} ({parameter.Name}) must be a number, got '{value.Trim()}'";
            default:

                return null;
        }
    }

    internal static string TooFew(int expected, int actual) =>
        $"expected at least {expected} argument{(expected == 1 ? "" : "s")}, got {actual}";

    private static string? CheckInt(IReadOnlyList<string> args, int index, string name) =>
        int.TryParse(args[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? null
            : $"argument {index + 1} ({name}) must be an integer, got '{args[index].Trim()}'";

    private static string? CheckFloat(IReadOnlyList<string> args, int index, string name) =>
        float.TryParse(args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? null
            : $"argument {index + 1} ({name}) must be a number, got '{args[index].Trim()}'";

    private static string? CheckInts(IReadOnlyList<string> args, int start, int count, string[] names)
    {
        for (var i = 0; i < count && start + i < args.Count; i++)
        {
            if (CheckInt(args, start + i, names[i]) is { } error)
                return error;
        }

        return null;
    }

    private static string? CheckFloats(IReadOnlyList<string> args, int start, int count, string[] names)
    {
        for (var i = 0; i < count && start + i < args.Count; i++)
        {
            if (CheckFloat(args, start + i, names[i]) is { } error)
                return error;
        }

        return null;
    }

    private static bool ContainsFalse(IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (arg.Contains("false", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static DirectiveForm Literal(string literal) => new([], 1)
    {
        Literal = literal,
        Validator = args => args.Count == 1 && args[0].Trim().Equals(literal, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"expected '{literal}'",
    };

    private static DirectiveForm NoArgsForm() => new([], 0)
    {
        Validator = args => args.Count == 0 ? null : "expected no arguments",
    };

    private static Parameter I(string name) => new(name, ParameterKind.Int);
    private static Parameter F(string name) => new(name, ParameterKind.Float);
    private static Parameter T(string name) => new(name, ParameterKind.Text);
    private static Parameter Opt(Parameter parameter) => parameter with { Optional = true };
    private static Parameter Rep(Parameter parameter) => parameter with { Repeated = true };

    private static Directive D(string name, string summary, DirectiveScope scope, params Parameter[] parameters)
    {
        var minArgs = 0;

        foreach (var parameter in parameters)
        {
            if (!parameter.Optional)
                minArgs++;
        }

        return new Directive(name, parameters, summary, minArgs, scope);
    }

    private static readonly DirectiveValidator PolysValidator = args =>
    {
        if (ContainsFalse(args))
            return null;
        if (args.Count < 3)
            return TooFew(3, args.Count);

        return CheckInt(args, 0, "red") ?? CheckInt(args, 1, "green") ?? CheckInt(args, 2, "blue");
    };

    private static readonly DirectiveValidator WeatherValidator = args =>
    {
        if (args.Count == 0)
            return null;
        var first = args[0].Trim();

        if (first.Length == 0
            || first.Equals("true", StringComparison.OrdinalIgnoreCase)
            || first.Equals("false", StringComparison.OrdinalIgnoreCase))
            return null;
        if (args.Count < 3)
            return TooFew(3, args.Count);

        return CheckInt(args, 0, "red") ?? CheckInt(args, 1, "green") ?? CheckInt(args, 2, "blue");
    };

    private static readonly DirectiveValidator MountainsValidator = args =>
    {
        if (ContainsFalse(args))
            return null;
        if (args.Count < 1)
            return TooFew(1, 0);

        return CheckInt(args, 0, "seed");
    };

    private static readonly DirectiveValidator CloudsValidator = args =>
    {
        if (ContainsFalse(args))
            return null;
        if (args.Count == 1)
            return CheckInt(args, 0, "seed");
        if (args.Count < 4)
            return TooFew(4, args.Count);
        var error = CheckInt(args, 0, "red")
                    ?? CheckInt(args, 1, "green")
                    ?? CheckInt(args, 2, "blue")
                    ?? CheckInt(args, 3, "density");

        if (error is not null)
            return error;

        return args.Count >= 5 ? CheckInt(args, 4, "height") : null;
    };

    private static readonly DirectiveValidator SetValidator = args =>
    {
        if (args.Count < 4)
            return TooFew(4, args.Count);
        var error = CheckInt(args, 1, "x") ?? CheckInt(args, 2, "z") ?? CheckInt(args, 3, "angle");

        if (error is not null)
            return error;

        // The parser reads pitch/roll/scale leniently, so only the height is enforced.
        return args.Count >= 5 ? CheckFloat(args, 4, "height") : null;
    };

    private static readonly DirectiveValidator FSetValidator = args =>
    {
        if (args.Count < 5)
            return TooFew(5, args.Count);

        return CheckInt(args, 1, "x")
               ?? CheckInt(args, 2, "z")
               ?? CheckFloat(args, 3, "height")
               ?? CheckInt(args, 4, "angle");
    };

    private static readonly string[] TriggerNames = ["width", "height", "depth", "offsetX", "offsetY", "offsetZ"];

    private static readonly DirectiveValidator ChkValidator = args =>
    {
        if (args.Count < 4)
            return TooFew(4, args.Count);
        var error = CheckInt(args, 1, "x") ?? CheckInt(args, 2, "z") ?? CheckInt(args, 3, "angle");

        if (error is not null)
            return error;
        if (args.Count >= 5 && CheckFloat(args, 4, "height") is { } height)
            return height;

        return args.Count == 11 ? CheckFloats(args, 5, 6, TriggerNames) : null;
    };

    private static readonly DirectiveValidator FChkValidator = args =>
    {
        if (args.Count < 5)
            return TooFew(5, args.Count);
        var error = CheckInt(args, 1, "x")
                    ?? CheckInt(args, 2, "z")
                    ?? CheckFloat(args, 3, "height")
                    ?? CheckInt(args, 4, "angle");

        if (error is not null)
            return error;

        return args.Count == 11 ? CheckFloats(args, 5, 6, TriggerNames) : null;
    };

    private static readonly DirectiveValidator FixValidator = args =>
    {
        if (args.Count < 5)
            return TooFew(5, args.Count);
        var error = CheckInt(args, 1, "x")
                    ?? CheckInt(args, 2, "z")
                    ?? CheckInt(args, 3, "y")
                    ?? CheckInt(args, 4, "angle");

        if (error is not null)
            return error;

        return args.Count == 11 ? CheckFloats(args, 5, 6, TriggerNames) : null;
    };

    private static readonly DirectiveValidator ColorOrGreenValidator = args =>
    {
        if (args.Count == 1 && args[0].Trim().Equals("g", StringComparison.Ordinal))
            return null;
        if (args.Count < 3)
            return TooFew(3, args.Count);

        return CheckInt(args, 0, "red") ?? CheckInt(args, 1, "green") ?? CheckInt(args, 2, "blue");
    };

    private static List<Directive> BuildStage()
    {
        const DirectiveScope S = DirectiveScope.Stage;
        var directives = new List<Directive>
        {
            D("snap", "Sets the sky snap colour.", S, I("red"), I("green"), I("blue")),
            D("sky", "Sets the sky colour.", S, I("red"), I("green"), I("blue")),
            D("ground", "Sets the ground colour and tints piles built after it.", S, I("red"), I("green"), I("blue")),
            D("fog", "Sets the fog colour.", S, I("red"), I("green"), I("blue")),
            D("flameColor1", "Sets the outer wasted-car flame colour.", S, I("red"), I("green"), I("blue")),
            D("flameColor2", "Sets the inner wasted-car flame colour.", S, I("red"), I("green"), I("blue")),
            D("flameColor3", "Sets the pre-fire ember colour.", S, I("red"), I("green"), I("blue")),
            D("sandcolor", "Sets the sand colour.", S, I("red"), I("green"), I("blue")),
            D("shallowwater", "Sets the shallow water colour.", S, I("red"), I("green"), I("blue")),
            D("deepwater", "Sets the deep water colour.", S, I("red"), I("green"), I("blue")),
            D(
                "polys",
                "Sets the ground polygon colour, or false to hide ground polygons.",
                S,
                I("red"),
                I("green"),
                I("blue")
            ) with
            {
                Validator = PolysValidator,
                Alternatives = [Literal("false")],
            },
            D(
                "rain",
                "Enables rain with an optional colour, or disables it with false.",
                S,
                I("red"),
                I("green"),
                I("blue")
            ) with
            {
                Validator = WeatherValidator,
                Alternatives = [NoArgsForm(), Literal("true"), Literal("false")],
            },
            D(
                "snow",
                "Enables snow with an optional colour, or disables it with false.",
                S,
                I("red"),
                I("green"),
                I("blue")
            ) with
            {
                Validator = WeatherValidator,
                Alternatives = [NoArgsForm(), Literal("true"), Literal("false")],
            },
            D(
                "texture",
                "Sets the ground texture colour and its blend weight.",
                S,
                I("red"),
                I("green"),
                I("blue"),
                I("weight")
            ),
            D(
                "clouds",
                "Sets cloud colour, density and optional height; also accepts a seed or false.",
                S,
                I("red"),
                I("green"),
                I("blue"),
                I("density"),
                Opt(I("height"))
            ) with
            {
                Validator = CloudsValidator,
                Alternatives =
                [
                    new DirectiveForm([I("seed")], 1)
                    {
                        Validator = args => args.Count == 1 ? CheckInt(args, 0, "seed") : "expected a single seed",
                    },
                    Literal("false"),
                ],
            },
            D("mountains", "Sets the mountain seed, or false to disable mountains.", S, I("seed")) with
            {
                Validator = MountainsValidator,
                Alternatives = [Literal("false")],
            },
            D("cloudcoverage", "Sets the cloud coverage amount.", S, F("value")),
            D("mountaincoverage", "Sets the mountain coverage amount.", S, F("value")),
            D("gravity", "Sets gravity for cars.", S, F("value")),
            D("grip", "Sets tyre grip for cars.", S, F("value")),
            D("powerloss", "Sets engine power loss.", S, F("value")),
            D("dam", "Sets the stage damage multiplier.", S, F("value")),
            D("lava", "Sets lava damage.", S, F("value")),
            D("maxhit", "Sets the maximum-hit impulse multiplier.", S, F("value")),
            D("recoil", "Sets car recoil.", S, F("value")),
            D("rage", "Sets the rage threshold, clamped to at least 1.", S, F("value")),
            D("watergrace", "Sets the seconds a car may stay in water before drowning.", S, F("value")),
            D("watertransparency", "Sets water transparency from 0 to 1.", S, F("value")),
            D("startheight", "Sets the spawn height offset applied to every car.", S, F("value")),
            D("soundtrackfreqmul", "Multiplies the soundtrack frequency.", S, F("value")),
            D("soundtracktempomul", "Multiplies the soundtrack tempo.", S, F("value")),
            D("soundtrackloop", "Loops the soundtrack between two times, in seconds.", S, F("start"), F("end")),
            D("density", "Sets fog density.", S, I("value")),
            D("fadefrom", "Sets the distance where fog starts fading.", S, I("value")),
            D("distfog", "Sets the fog fade distance.", S, I("value")),
            D("modeloffset", "Offsets piece model indices.", S, I("value")),
            D("sealevel", "Sets the water sea level.", S, I("value")),
            D("seabed", "Sets the seabed depth.", S, I("value")),
            D("drowndepth", "Sets the depth at which cars drown.", S, I("value")),
            D("nlaps", "Sets the number of laps.", S, I("value")),
            D("#editor_ungrouped_order", "Editor-only ordering index for ungrouped pieces.", S, I("value")),
            D("lightdir", "Sets the light direction vector.", S, F("x"), F("y"), F("z")),
            D(
                "pulsegrnd",
                "Pulses ground colours by base + amplitude * sin(time * speed).",
                S,
                F("base"),
                F("amplitude"),
                F("speed")
            ),
            D(
                "flameSnapDiv",
                "Sets the per-channel fire snap divisors.",
                S,
                F("outer"),
                F("inner"),
                F("ember")
            ),
            D("lightson", "Enables vehicle lights.", S),
            D("swapRotY", "Swaps the Y offset and rotation conventions for placements.", S),
            D("reverseChkY", "Reverses checkpoint Y handling.", S),
            D("aerial", "Marks the stage as aerial.", S),
            D("stats", "Enables recharged car stats.", S),
            D("noarrow", "Hides the navigation arrow.", S),
            D("disableArrow", "Hides the navigation arrow.", S),
            D("#editor_ungrouped", "Starts the ungrouped editor section.", S),
            D("stars", "Enables or disables stars.", S, Opt(T("enabled"))),
            D(
                "set",
                "Places a part at x/z with a yaw and optional height, tilt and scale.",
                S,
                T("part"),
                I("x"),
                I("z"),
                I("angle"),
                Opt(F("height")),
                Opt(F("pitch")),
                Opt(F("roll")),
                Opt(F("scale"))
            ) with { Validator = SetValidator },
            D(
                "fset",
                "Places a part with phy's float-compat order: absolute height before yaw.",
                S,
                T("part"),
                I("x"),
                I("z"),
                F("height"),
                I("angle"),
                Opt(F("pitch")),
                Opt(F("roll")),
                Opt(F("scale"))
            ) with { Validator = FSetValidator },
            D(
                "chk",
                "Places a checkpoint with an optional height and six optional trigger bounds.",
                S,
                T("part"),
                I("x"),
                I("z"),
                I("angle"),
                Opt(F("height")),
                Opt(F("width")),
                Opt(F("triggerHeight")),
                Opt(F("depth")),
                Opt(F("offsetX")),
                Opt(F("offsetY")),
                Opt(F("offsetZ"))
            ) with { Validator = ChkValidator },
            D(
                "fchk",
                "Places a checkpoint with an absolute height before yaw and optional trigger bounds.",
                S,
                T("part"),
                I("x"),
                I("z"),
                F("height"),
                I("angle"),
                Opt(F("width")),
                Opt(F("triggerHeight")),
                Opt(F("depth")),
                Opt(F("offsetX")),
                Opt(F("offsetY")),
                Opt(F("offsetZ"))
            ) with { Validator = FChkValidator },
            D(
                "fix",
                "Places a fix hoop at x/y/z with a yaw and optional trigger bounds.",
                S,
                T("part"),
                I("x"),
                I("z"),
                I("y"),
                I("angle"),
                Opt(F("width")),
                Opt(F("triggerHeight")),
                Opt(F("depth")),
                Opt(F("offsetX")),
                Opt(F("offsetY")),
                Opt(F("offsetZ"))
            ) with { Validator = FixValidator },
            D(
                "model",
                "Places a free model at x/y/z with roll, yaw and pitch.",
                S,
                T("model"),
                I("x"),
                I("y"),
                I("z"),
                I("roll"),
                I("yaw"),
                I("pitch")
            ),
            D(
                "pile",
                "Places a procedural pile at x/z with the given seed and dimensions.",
                S,
                I("seed"),
                I("width"),
                I("height"),
                I("x"),
                I("z")
            ),
            D("xstart", "Sets per-player spawn X coordinates.", S, T("cars"), Rep(T("value"))),
            D("ystart", "Sets per-player spawn Y coordinates.", S, T("cars"), Rep(T("value"))),
            D("zstart", "Sets per-player spawn Z coordinates.", S, T("cars"), Rep(T("value"))),
            D("xzstart", "Sets per-player spawn yaw.", S, T("cars"), Rep(T("value"))),
            D("xystart", "Sets per-player spawn pitch.", S, T("cars"), Rep(T("value"))),
            D("zystart", "Sets per-player spawn roll.", S, T("cars"), Rep(T("value"))),
            D(
                "angle",
                "Sets per-player spawn yaw (ds-addons spelling of xzstart).",
                S,
                T("cars"),
                Rep(T("value"))
            ),
            D(
                "campspot",
                "Defines where a computer driver waits for the player.",
                S,
                T("id"),
                T("checkpoint"),
                T("x"),
                T("z"),
                T("areaX"),
                T("areaZ"),
                T("areaRadius")
            ),
            D(
                "deathzone",
                "Places a cylindrical damage hazard with optional flame particles and colour.",
                S,
                I("x"),
                I("y"),
                I("z"),
                I("radius"),
                I("height"),
                I("damage"),
                I("interval"),
                I("fire"),
                Opt(T("particles")),
                Opt(T("red")),
                Opt(T("green")),
                Opt(T("blue"))
            ),
            D(
                "terrain",
                "Sets terrain heights starting at a column and row.",
                S,
                I("column"),
                I("row"),
                Rep(I("height"))
            ),
            D(
                "sandmap",
                "Sets sand heights starting at a column and row.",
                S,
                I("column"),
                I("row"),
                Rep(I("height"))
            ),
            D(
                "island",
                "Adds a rectangular island to the ocean.",
                S,
                I("left"),
                I("bottom"),
                I("right"),
                I("top")
            ),
            D(
                "scenery",
                "Selects the ocean scenery mode with optional beach extension and angle.",
                S,
                T("kind"),
                Opt(T("beach")),
                Opt(T("extension")),
                Opt(T("angle"))
            ),
            D("soundtrack", "Sets the soundtrack folder and file.", S, T("folder"), T("file")),
            D("soundtrackremaster", "Sets the remastered soundtrack folder and file.", S, T("folder"), T("file")),
            D("maxr", "Places a right wall row.", S, I("count"), I("position"), I("start")),
            D("maxl", "Places a left wall row.", S, I("count"), I("position"), I("start")),
            D("maxt", "Places a top wall row.", S, I("count"), I("position"), I("start")),
            D("maxb", "Places a bottom wall row.", S, I("count"), I("position"), I("start")),
            D(
                "amodel",
                "Embeds a model from an inline payload, with an optional source URL.",
                S,
                T("label"),
                T("data"),
                Opt(T("url"))
            ),
            D(
                "amodel2",
                "Embeds a model whose payload continues on following //- lines.",
                S,
                T("label"),
                I("lines")
            ),
            D("name", "Sets the stage name; commas are allowed in the text.", S, T("text")),
            D("desc", "Sets the stage briefing text; commas are allowed.", S, T("text")),
            D("stagemaker", "Records the stage maker; commas are allowed.", S, T("text")),
            D("#editor_group", "Starts an editor hierarchy group; commas are allowed.", S, T("text")),
            D("publish", "Read but ignored by the stage loader.", S, Opt(T("value"))),
            D("detail", "Read but ignored by the stage loader.", S, Opt(T("value"))),
            D("wall", "Read but ignored by the stage loader.", S, Opt(T("value"))),
            D("damagevents", "Read but ignored by the stage loader.", S, Opt(T("value"))),
            D("lavavents", "Read but ignored by the stage loader.", S, Opt(T("value"))),
        };

        return directives;
    }

    private static List<Directive> BuildRad()
    {
        const DirectiveScope R = DirectiveScope.Rad;
        var directives = new List<Directive>
        {
            D("1stColor", "Assigns the first car colour.", R, I("red"), I("green"), I("blue")),
            D("2ndColor", "Assigns the second car colour.", R, I("red"), I("green"), I("blue")),
            D("3rdColor", "Assigns the third car colour.", R, I("red"), I("green"), I("blue")),
            D("4thColor", "Assigns the fourth car colour.", R, I("red"), I("green"), I("blue")),
            D("1stWheelColor", "Assigns the first wheel colour.", R, I("red"), I("green"), I("blue")),
            D("2ndWheelColor", "Assigns the second wheel colour.", R, I("red"), I("green"), I("blue")),
            D("3rdWheelColor", "Assigns the third wheel colour.", R, I("red"), I("green"), I("blue")),
            D("4thWheelColor", "Assigns the fourth wheel colour.", R, I("red"), I("green"), I("blue")),
            D(
                "c",
                "Sets the polygon colour, or g inside a polygon for ground colour.",
                R,
                I("red"),
                I("green"),
                I("blue")
            ) with
            {
                Validator = ColorOrGreenValidator,
                Alternatives = [Literal("g")],
            },
            D("swits", "Sets the three boost gear speeds.", R, I("first"), I("second"), I("third")),
            D("acelf", "Sets the three acceleration values.", R, F("first"), F("second"), F("third")),
            D("handb", "Sets the handbrake strength.", R, I("value")),
            D("airc", "Sets the air control amount.", R, I("value")),
            D("lift", "Sets the lift force.", R, I("value")),
            D("revlift", "Sets the reverse lift force.", R, I("value")),
            D("powerloss", "Sets the engine power loss.", R, I("value")),
            D("flipy", "Sets the car flip offset.", R, I("value")),
            D("msquash", "Sets the mass squash factor.", R, I("value")),
            D("clrad", "Sets the car radius.", R, I("value")),
            D("maxmag", "Sets the maximum magnitude stat and marks it present.", R, I("value")),
            D("enginsignature", "Sets the engine sound signature.", R, I("value")),
            D("turnradius", "Sets the turn radius.", R, I("value")),
            D("div", "Sets the geometry divisor (percent / 10).", R, I("value")),
            D("idiv", "Sets the geometry divisor (percent / 100).", R, I("value")),
            D("iwid", "Sets the wheel width scale (percent / 100).", R, I("value")),
            D("ScaleX", "Sets the model X scale (percent / 100).", R, I("value")),
            D("ScaleY", "Sets the model Y scale (percent / 100).", R, I("value")),
            D("ScaleZ", "Sets the model Z scale (percent / 100).", R, I("value")),
            D("xy", "Sets the current box's X rotation.", R, I("value")),
            D("zy", "Sets the current box's Z rotation.", R, I("value")),
            D("radx", "Sets the current box's X radius.", R, I("value")),
            D("rady", "Sets the current box's Y radius.", R, I("value")),
            D("radz", "Sets the current box's Z radius.", R, I("value")),
            D("tx", "Sets the current box's X translation.", R, I("value")),
            D("ty", "Sets the current box's Y translation.", R, I("value")),
            D("tz", "Sets the current box's Z translation.", R, I("value")),
            D("skid", "Sets the current box's surface type.", R, I("value")),
            D("airs", "Sets the air resistance.", R, F("value")),
            D("turn", "Sets the turn rate.", R, F("value")),
            D("grip", "Sets the tyre grip.", R, F("value")),
            D("bounce", "Sets the bounce factor.", R, F("value")),
            D("simag", "Sets the steering image/response factor.", R, F("value")),
            D("moment", "Sets the moment of inertia.", R, F("value")),
            D("comprad", "Sets the compression radius.", R, F("value")),
            D("push", "Sets the forward push.", R, F("value")),
            D("revpush", "Sets the reverse push.", R, F("value")),
            D("dammult", "Sets the damage multiplier.", R, F("value")),
            D("dishandle", "Sets the handling value.", R, F("value")),
            D("handling", "Sets the handling value (physhot scale).", R, F("value")),
            D("outdam", "Sets the outgoing damage multiplier.", R, F("value")),
            D("roadgrip", "Sets grip while on the road.", R, F("value")),
            D("offroadgrip", "Sets grip while off the road.", R, F("value")),
            D("offtrackgrip", "Sets grip while off the track.", R, F("value")),
            D("gripmul", "Sets the current box's traction multiplier.", R, F("value")),
            D(
                "w",
                "Adds a wheel at x/y/z with steering, width and height.",
                R,
                I("x"),
                I("y"),
                I("z"),
                I("steers"),
                I("width"),
                I("height")
            ),
            D(
                "rims",
                "Defines wheel rim colour, size, depth and optional shininess.",
                R,
                I("red"),
                I("green"),
                I("blue"),
                I("size"),
                I("depth"),
                Opt(I("shiny"))
            ),
            D("p", "Adds a polygon point.", R, I("x"), I("y"), I("z")),
            D("tri", "Adds a polygon triangle.", R, I("a"), I("b"), I("c")),
            D("mtri", "Adds a mesh collision triangle.", R, I("a"), I("b"), I("c")),
            D("mv", "Adds a mesh collision vertex.", R, F("x"), F("y"), F("z")),
            D("hullv", "Adds a collision hull vertex.", R, F("x"), F("y"), F("z")),
            D("atp", "Adds an attachment point.", R, F("x"), F("z")),
            D("atline", "Adds an attachment line on the x or z axis.", R, T("axis"), F("offset")),
            D("decal", "Sets the current polygon's decal offset.", R, Opt(F("offset"))),
            D(
                "shiny",
                "Makes the current polygon shiny with optional strength and brightness.",
                R,
                Opt(F("strength")),
                Opt(F("brightness"))
            ),
            D("wheel", "Starts a custom wheel or selects its index.", R, Opt(I("index"))),
            D("gr", "Controls the current polygon's line type; -10, -18 and -13 are special values.", R, I("value")),
            D("name", "Sets the car or part name.", R, T("text")),
            D("class", "Sets the car class.", R, T("text")),
            D("stonecold", "Marks the model as stone cold (no outline colouring).", R),
            D("newstone", "Marks the model as new stone.", R),
            D("road", "Marks the polygon as a road surface.", R),
            D("notroad", "Marks the polygon as not a road surface.", R),
            D("shadow", "Makes the model cast a shadow.", R),
            D("gshadow", "Makes the model cast a ground shadow.", R),
            D("stats", "Starts a recharged stats block.", R),
            D("glass", "Makes the current polygon glass.", R),
            D("light", "Makes the current polygon a light.", R),
            D("lightB", "Makes the current polygon a light.", R),
            D("lightBrake", "Makes the current polygon a brake light.", R),
            D("lightR", "Makes the current polygon a reverse light.", R),
            D("lightF", "Makes the current polygon a light.", R),
            D("proad", "Marks the current polygon as a coloured road edge.", R),
            D("noOutline", "Removes the current polygon's outline.", R),
            D("phyangulation", "Uses Phyrexian triangulation for the current polygon.", R),
            D("libtess", "Uses LibTess triangulation for the current polygon.", R),
            D("dam", "Marks the current box as damaging.", R),
            D("notwall", "Marks the current box as not a wall.", R),
            D("fs", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("gwgr", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("disp", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("disline", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("grounded", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("tracks", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("decorative", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("detail", "Marks the current polygon as detail, which the stage editor can hide on a piece.", R),
            D("author", "Read but ignored by the rad parser.", R, Opt(T("value"))),
            D("desc", "Read but ignored by the rad parser.", R, Opt(T("value"))),
        };

        return directives;
    }
}
