using System.Globalization;
using FixedMathSharp;
using NFMWorldLibrary;

namespace NFMWorld.Archive;

public static class PublishedCarStats
{
    public sealed record Field(string Key, string Label, Func<CarStats, string> Read, Func<CarStats, string, CarStats> Apply);

    public sealed record Group(string Label, IReadOnlyList<Field> Fields);

    public static IReadOnlyList<string> Engines { get; } =
    [
        "Normal Engine", "V8 Engine", "Retro Engine", "Power Engine",
        "Diesel Engine", "Track Engine", "Rocket Engine"
    ];

    public static IReadOnlyList<Group> Groups { get; } =
    [
        new(
            "Performance",
            [
                new(
                    "swits",
                    "Speed by gear",
                    s => Join(Format(s.Swits.X), Format(s.Swits.Y), Format(s.Swits.Z)),
                    (s, v) =>
                    {
                        var gears = Gears(v);

                        return s with { Swits = new(Integer(gears[0]), Integer(gears[1]), Integer(gears[2])) };
                    }
                ),
                new(
                    "acelf",
                    "Acceleration by gear",
                    s => Join(Format(s.Acelf.X), Format(s.Acelf.Y), Format(s.Acelf.Z)),
                    (s, v) =>
                    {
                        var gears = Gears(v);

                        return s with
                    {
                        Acelf = new(
                            NumberOrOriginal(gears[0], s.Acelf.X),
                            NumberOrOriginal(gears[1], s.Acelf.Y),
                            NumberOrOriginal(gears[2], s.Acelf.Z)
                        )
                    };
                    }
                )
            ]
        ),
        new(
            "Car",
            [
                new("class", "Class", s => s.Class ?? "", (s, v) => s with { Class = v.Length == 0 ? null : Caption(v) }),
                new(
                    "name",
                    "Model name",
                    s => s.Name,
                    (s, v) => s with
                {
                    Name = v.Length == 0 ? throw new FormatException("Enter a model name.") : Caption(v)
                }
                ),
                new("enginsignature", "Engine", s => Format(s.Enginsignature), (s, v) => s with { Enginsignature = Engine(v) }),
                new("moment", "Strength", s => Format(s.Moment), (s, v) => s with { Moment = Number(v) }),
                new("maxmag", "Durability", s => Format(s.Maxmag), (s, v) => s with { Maxmag = Integer(v), HasMaxmag = true }),
                new("dammult", "Damage multiplier", s => Format(s.Dammult), (s, v) => s with { Dammult = Number(v) })
            ]
        ),
        new(
            "Combat",
            [
                new("push", "Pushes others", s => Format(s.Push), (s, v) => s with { Push = Number(v) }),
                new("revpush", "Gets pushed", s => Format(s.Revpush), (s, v) => s with { Revpush = Number(v) }),
                new("lift", "Lifts others", s => Format(s.Lift), (s, v) => s with { Lift = Integer(v) }),
                new("revlift", "Gets lifted", s => Format(s.Revlift), (s, v) => s with { Revlift = Integer(v) })
            ]
        ),
        new(
            "Stat bars",
            [
                new("outdam", "Endurance", s => Format(s.Outdam), (s, v) => s with { Outdam = Number(v) }),
                new("dishandle", "Steering rating", s => Format(s.Dishandle), (s, v) => s with { Dishandle = Number(v) })
            ]
        ),
        new(
            "Handling",
            [
                new("handb", "Handbrake", s => Format(s.Handb), (s, v) => s with { Handb = Integer(v) }),
                new("turn", "Steering sensitivity", s => Format(s.Turn), (s, v) => s with { Turn = Number(v) }),
                new("grip", "Tire grip", s => Format(s.Grip), (s, v) => s with { Grip = Number(v) }),
                new("bounce", "Bounce", s => Format(s.Bounce), (s, v) => s with { Bounce = Number(v) })
            ]
        ),
        new(
            "Air and motion",
            [
                new("airs", "Aerial rotation", s => Format(s.Airs), (s, v) => s with { Airs = Number(v) }),
                new("airc", "Aerial control", s => Format(s.Airc), (s, v) => s with { Airc = Integer(v) }),
                new("powerloss", "Power loss", s => Format(s.Powerloss), (s, v) => s with { Powerloss = Integer(v) }),
                new("turnradius", "Turn radius", s => Format(s.TurnRadius), (s, v) => s with { TurnRadius = Integer(v) }),
                new("simag", "Dust", s => Format(s.Simag), (s, v) => s with { Simag = Number(v) }),
                new("flipy", "Roof height", s => Format(s.Flipy), (s, v) => s with { Flipy = Integer(v) })
            ]
        ),
        new(
            "Collision",
            [
                new("comprad", "Hitbox radius", s => Format(s.Comprad), (s, v) => s with { Comprad = Number(v) }),
                new("clrad", "Collision radius", s => Format(s.Clrad), (s, v) => s with { Clrad = Integer(v) }),
                new("msquash", "Roof damage", s => Format(s.Msquash), (s, v) => s with { Msquash = Integer(v) })
            ]
        ),
        new(
            "Surfaces",
            [
                new(
                    "roadgrip",
                    "Road grip",
                    s => s.RoadGrip is { } grip ? Format(grip) : "",
                    (s, v) => s with
                {
                    RoadGrip = v.Length == 0 ? null : Number(v)
                }
                ),
                new(
                    "offroadgrip",
                    "Off-road grip",
                    s => s.OffRoadGrip is { } grip ? Format(grip) : "",
                    (s, v) => s with
                {
                    OffRoadGrip = v.Length == 0 ? null : Number(v)
                }
                ),
                new(
                    "offtrackgrip",
                    "Off-track grip",
                    s => s.OffTrackGrip is { } grip ? Format(grip) : "",
                    (s, v) => s with
                {
                    OffTrackGrip = v.Length == 0 ? null : Number(v)
                }
                )
            ]
        )
    ];

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Format(Fixed64 value)
    {
        var single = (float)value;

        return (Fixed64)single == value
            ? single.ToString("R", CultureInfo.InvariantCulture)
            : ((double)value).ToString("R", CultureInfo.InvariantCulture);
    }

    private static Fixed64 NumberOrOriginal(string text, Fixed64 original) => text == Format(original) ? original : Number(text);
    private static string Join(string first, string second, string third) => $"{first}, {second}, {third}";

    private static string[] Gears(string value)
    {
        var gears = value.Split(',', StringSplitOptions.TrimEntries);

        return gears.Length == 3 ? gears : throw new FormatException("Enter three comma-separated gear values.");
    }

    private static int Integer(string value) => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static sbyte Engine(string value)
    {
        var index = Integer(value);

        return index >= 0 && index < Engines.Count ? (sbyte)index : throw new FormatException("Choose an engine.");
    }

    private static Fixed64 Number(string value)
    {
        var number = double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

        if (!double.IsFinite(number) || Math.Abs(number) > 1_000_000)
            throw new FormatException("Enter a finite value between -1000000 and 1000000.");

        return (Fixed64)number;
    }

    private static string Caption(string value)
        => value.Length <= 120 && !value.Any(char.IsControl)
            ? value : throw new FormatException("Enter up to 120 characters without control characters.");
}
