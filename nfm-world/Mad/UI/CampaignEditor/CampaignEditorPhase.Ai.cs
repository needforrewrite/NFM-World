using System.Globalization;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;
using SignalsDotnet;
using static NFMWorld.UI.Components.CampaignControls;

namespace NFMWorld.Gameplay;

public sealed partial class CampaignEditorPhase
{
    private readonly Dictionary<string, IReadOnlyList<AiParameterInfo>> _aiParameters = [];

    private IReadOnlyList<AiParameterInfo> Parameters(string ai)
    {
        if (_aiParameters.TryGetValue(ai, out var cached))
            return cached;

        var parameters = AiCatalog.Parameters(ai);

        // An archive AI may not have been downloaded yet, so an empty answer is asked again.
        if (parameters.Count > 0)
            _aiParameters[ai] = parameters;

        return parameters;
    }

    private IEnumerable<Node?> AiForm()
    {
        if (SelectedStage is not { } stage)
        {
            yield return NoStages("AI settings are per stage.");

            yield break;
        }

        var drivers = stage.Drivers;

        yield return Card(
            "OPPONENT AI",
            "Drives every opponent on this stage. Highlighted settings are changed from the AI's defaults.",
            [
                Line(
                    "AI",
                    Value(Shorten(drivers.Id)),
                    Command(
                        "CHANGE",
                        () => _picker.Open(
                            AssetKind.Ai,
                            (id, _) =>
                            {
                                if (SelectedStage is { } current && current.Drivers.Id != id)
                                    Update(current with { Drivers = current.Drivers with { Id = id, Parameters = [] } });
                            }
                        ),
                        "Campaign change ai"
                    )
                ),
                ParameterForm(
                    drivers.Id,
                    () => SelectedStage!.Drivers.Parameters,
                    (values, rebuild) => Update(
                        SelectedStage!with { Drivers = SelectedStage!.Drivers with { Parameters = values } },
                        rebuild
                    ),
                    "stage"
                )
            ],
            wide: true
        );

        var overridden = drivers.CarIds.Keys.Union(drivers.CarParameters.Keys).ToArray();

        foreach (var car in overridden)
        {
            var own = drivers.CarIds.GetValueOrDefault(car);
            var inherits = own is null || own == drivers.Id;

            yield return Card(
                CarName(car).ToUpperInvariant(),
                inherits
                    ? "Used when this car is an opponent. Settings left empty follow the stage's."
                    : "Used when this car is an opponent. The stage's settings do not apply to another AI.",
                [
                    Line(
                        "AI",
                        Value(own is null ? $"{Shorten(drivers.Id)} (same as the stage)" : Shorten(own)),
                        [
                            .. own is null ? Array.Empty<Node>() : [Command("USE STAGE AI", () => SetCarAi(car, null))],
                            Command(
                                "CHANGE",
                                () => _picker.Open(AssetKind.Ai, (id, _) => SetCarAi(car, id)),
                                "Campaign change ai " + car
                            )
                        ]
                    ),
                    ParameterForm(
                        own ?? drivers.Id,
                        () => SelectedStage!.Drivers.CarParameters.GetValueOrDefault(car) ?? [],
                        (values, rebuild) => Update(
                            SelectedStage!with
                            {
                                Drivers = SelectedStage!.Drivers with
                                {
                                    CarParameters = With(SelectedStage!.Drivers.CarParameters, car, values)
                                }
                            },
                            rebuild
                        ),
                        car,
                        inherits ? drivers.Parameters : null
                    )
                ],
                Command(
                    "REMOVE",
                    () => Update(
                        stage with
                        {
                            Drivers = drivers with
                            {
                                CarIds = Without(drivers.CarIds, car),
                                CarParameters = Without(drivers.CarParameters, car)
                            }
                        }
                    ),
                    "Campaign remove override " + car
                ),
                wide: true
            );
        }

        yield return Card(
            "CAR OVERRIDES",
            "Click a car to give it its own AI or settings on this stage.",
            [
                CarTiles(
                    "override",
                    overridden,
                    cars => Update(
                        stage with
                        {
                            Drivers = drivers with
                            {
                                CarIds = Keep(drivers.CarIds, cars),
                                CarParameters = cars.ToDictionary(
                                    car => car,
                                    car => drivers.CarParameters.GetValueOrDefault(car) ?? [],
                                    StringComparer.Ordinal
                                )
                            }
                        }
                    )
                )
            ],
            wide: true
        );
    }

    private static Dictionary<string, string> Keep(Dictionary<string, string> source, string[] keys)
        => source.Where(pair => keys.Contains(pair.Key)).ToDictionary(StringComparer.Ordinal);

    private void SetCarAi(string car, string? id)
    {
        if (SelectedStage is not { } stage)
            return;

        var drivers = stage.Drivers;
        Update(
            stage with
            {
                Drivers = drivers with
                {
                    CarIds = id is null ? Without(drivers.CarIds, car) : With(drivers.CarIds, car, id),
                    // Parameters belong to the AI they were written for.
                    CarParameters = With(drivers.CarParameters, car, [])
                }
            }
        );
    }

    private static Node ParameterForm(
        string ai,
        IReadOnlyList<AiParameterInfo> declared,
        Func<Dictionary<string, string>> read,
        Action<Dictionary<string, string>, bool> write,
        string scope,
        Dictionary<string, string>? inherited,
        string[] campSpots
    )
    {
        var values = read();

        return Sx.View(
            style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, flexWrap: Wrap.Wrap, gapColumn: 8, gapRow: 8),
            children:
            [
                declared.Count == 0 ? Paragraph($"{ai} declares no settings.") : null,
                .. declared.Select(parameter =>
                    {
                        var key = parameter.Name;
                        var current = values.GetValueOrDefault(key) ?? "";
                        var changed = new Signal<bool>(current.Length > 0);
                        var unset = inherited?.GetValueOrDefault(key) is { Length: > 0 } stage
                            ? "Stage: " + (parameter.Values.Length > 0 ? Readable(stage) : stage)
                            : "Default";

                        void Set(string value, bool rebuild)
                        {
                            changed.Value = value.Length > 0;
                            write(value.Length == 0 ? Without(read(), key) : With(read(), key, value), rebuild);
                        }

                        if (parameter.CampSpots)
                            return ParameterCell(
                                Readable(key),
                                parameter.Description,
                                () => changed.Value,
                                CampSpotChips(campSpots, current, value => Set(value, true), $"Campaign parameter {scope} {key}"),
                                210
                            );

                        if (parameter is { Values.Length: 0, Range: { } range })
                            return ParameterCell(
                                Readable(key),
                                parameter.Description,
                                () => changed.Value,
                                NumberSlider(
                                    current,
                                    inherited?.GetValueOrDefault(key),
                                    range,
                                    value => Set(value, false),
                                    $"Campaign parameter {scope} {key}"
                                ),
                                210
                            );

                        return ParameterCell(
                            Readable(key),
                            parameter.Description,
                            () => changed.Value,
                            parameter.Values.Length > 0
                                ? Select(
                                    current,
                                    [("", unset), .. parameter.Values.Select(value => (value, Readable(value)))],
                                    value => Set(value, true),
                                    $"Campaign parameter {scope} {key}"
                                )
                                : Input(current, value => Set(value.Trim(), false), unset)
                        );
                    }
                ),
                // Values the AI no longer declares can only be removed.
                .. values.Where(pair => declared.All(parameter => parameter.Name != pair.Key))
                    .Select(pair => ParameterCell(
                            pair.Key,
                            $"Not a setting of this AI: {pair.Value}",
                            () => true,
                            Command(
                                "REMOVE",
                                () => write(Without(read(), pair.Key), true),
                                $"Campaign remove parameter {scope} {pair.Key}"
                            )
                        )
                    )
            ]
        );
    }

    private Node ParameterForm(
        string ai,
        Func<Dictionary<string, string>> read,
        Action<Dictionary<string, string>, bool> write,
        string scope,
        Dictionary<string, string>? inherited = null
    ) => ParameterForm(ai, Parameters(ai), read, write, scope, inherited, CampSpotIds());

    /// <summary>The selected stage's camp spot ids, read again on each rebuild in case the stage was edited.</summary>
    private string[] CampSpotIds()
    {
        if (SelectedStage is not { } stage
            || !Parameters(stage.Drivers.Id).Concat(
                stage.Drivers.CarIds.Values.SelectMany(Parameters)
            ).Any(parameter => parameter.CampSpots))
            return [];

        try
        {
            return CampSpot.IdsOn(stage.Stage);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return [];
        }
    }

    private static Node CampSpotChips(string[] offered, string current, Action<string> set, string name)
    {
        var chosen = current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // An id the stage no longer has stays visible so it can be removed.
        var ids = offered.Union(chosen).ToArray();

        if (ids.Length == 0)
            return Paragraph("None on this stage. Place them in the stage editor under TRIGGERS.");

        return Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, flexWrap: Wrap.Wrap, gapColumn: 5, gapRow: 5),
            children: ids.Select(id => Chip(
                    offered.Contains(id) ? id : id + " (missing)",
                    chosen.Contains(id),
                    on => set(string.Join(',', on ? chosen.Append(id) : chosen.Where(other => other != id))),
                    $"{name} {id}"
                )
            )
        );
    }

    /// <summary>
    /// A slider that rests on the inherited or default number, dimmed, until it is moved. A value typed into
    /// the file outside the range is kept and shown until then.
    /// </summary>
    private static Node NumberSlider(string initial, string? inherited, AiParameterRange range, Action<string> set, string name)
    {
        var text = new Signal<string>(initial);
        var rest = Parse(inherited) ?? range.Default;

        void Change2(string value)
        {
            if (value == text.Value)
                return;
            text.Value = value;
            set(value);
        }

        return Sx.View(
            name: () => name,
            style: () => Sx.Styles(width: 100.Percent(), height: 34, alignItems: Align.Center, gapColumn: 4),
            children:
            [
                Controls.Slider(
                    () => Parse(text.Value) ?? rest ?? range.Min,
                    value => Change2(AiParameterRange.Format(value)),
                    range.Min,
                    range.Max,
                    range.Increment,
                    compact: true
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 12,
                        horizontalAlignment: TextHorizontalAlignment.Right,
                        foregroundColor: text.Value.Length > 0 ? Theme.TextPrimary : Dim
                    ),
                    layout: () => Sx.Styles(width: 46, flexShrink: 0),
                    text: () => text.Value.Length > 0 ? text.Value
                        : rest is { } value ? AiParameterRange.Format(value) : "Default"
                ),
                Sx.View(
                    style: () => Sx.Styles(width: 24, flexShrink: 0),
                    children: Sx.Show(() => text.Value.Length > 0, () => Icon("×", () => Change2(""), name + " reset"))
                )
            ]
        );

        static double? Parse(string? value)
            => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                ? number
                : null;
    }

    private static Node ParameterCell(
        string name,
        string description,
        Func<bool> changed,
        Node field,
        float fieldWidth = 140
    ) => Sx.View(
        style: () => (changed()
            ? Box(new Color(38, 68, 126, 130), UiThemes.EditorBlue, 7)
            : Box(new Color(22, 42, 80, 70), new Color(128, 170, 255, 25), 7)).Over(
                Sx.Styles(
                    width: 380,
                    flexGrow: 1,
                    minWidth: 0,
                    alignItems: Align.Center,
                    gapColumn: 10,
                    paddingTop: 7,
                    paddingBottom: 7,
                    paddingLeft: 12,
                    paddingRight: 8
                )
            ),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(
                    flexGrow: 1,
                    width: 0,
                    minWidth: 0,
                    flexDirection: FlexDirection.Column,
                    gapRow: 1
                ),
                children: [Paragraph(name, 13, Theme.TextPrimary), Paragraph(description)]
            ),
            Sx.View(
                style: () => Sx.Styles(width: fieldWidth, flexShrink: 0, flexDirection: FlexDirection.Column),
                children: field
            )
        ]
    );

    /// <summary>"rubberBand" as "Rubber band".</summary>
    private static string Readable(string key)
    {
        var text = new System.Text.StringBuilder(key.Length + 4);

        foreach (var c in key)
        {
            if (char.IsUpper(c) && text.Length > 0)
                text.Append(' ');
            text.Append(text.Length == 0 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
        }

        return text.ToString();
    }
}
