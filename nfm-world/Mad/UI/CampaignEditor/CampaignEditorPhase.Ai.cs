using NFMWorld.Reactor;
using NFMWorld.UI;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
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
        Dictionary<string, string>? inherited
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
    ) => ParameterForm(ai, Parameters(ai), read, write, scope, inherited);

    private static Node ParameterCell(string name, string description, Func<bool> changed, Node field) => Sx.View(
        style: () => (changed()
            ? Box(new Color(38, 68, 126, 130), Theme.MenuBlue, 7)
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
                style: () => Sx.Styles(width: 140, flexShrink: 0, flexDirection: FlexDirection.Column),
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
