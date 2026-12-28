using System.Globalization;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.UI;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.Routes;
using NFMWorldLibrary;
using NFMWorldLibrary.Campaigns;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Radpack;
using NFMWorldLibrary.Util;
using static NFMWorld.UI.Components.CampaignControls;

namespace NFMWorld.Gameplay;

public sealed partial class CampaignEditorPhase
{
    private readonly Dictionary<string, IReadOnlyList<GamemodeConfigField>> _gamemodeFields = [];

    private CampaignStage? SelectedStage
        => _draft.Stages.Count == 0 ? null : _draft.Stages[Math.Clamp(_stage.Value, 0, _draft.Stages.Count - 1)];

    private static string CarName(string id)
        => BackendGameSparker.GetCar(id).Rad is { } car && !string.IsNullOrWhiteSpace(car.Stats.Name)
            ? car.Stats.Name
            : id;

    private static string StageTitle(CampaignStage stage)
        => stage.Title ?? MenuPreferences.GetStageName(VFS, $"data/stages/{stage.Stage}.txt") ?? stage.Stage;

    // ── Campaign tab ──────────────────────────────────────────────────

    private IEnumerable<Node?> CampaignForm()
    {
        yield return Card(
            "DETAILS",
            null,
            [
                Line("Name", Input(_draft.Name, value => Change(_draft with { Name = value }, rebuild: false))),
                Line(
                    "Description",
                    Input(
                        _draft.Description,
                        value => Change(_draft with { Description = value }, rebuild: false),
                        "What players see in the Archive"
                    )
                )
            ],
            wide: true
        );
        yield return Card(
            $"ROSTER  ({_draft.Roster.Count})",
            "Ordered from the weakest car to the strongest. Opponents are drawn from this list.",
            [
                _draft.Roster.Count == 0
                    ? Paragraph("No cars yet. Add the ones players and opponents can drive.", 13, center: true)
                : Flow(_draft.Roster.Select(RosterCar), 10)
            ],
            Command("ADD CAR", () => _picker.Open(AssetKind.Car, (id, _) => AddCar(id)), "Campaign add car", primary: true),
            wide: true
        );
    }

    private Node RosterCar(string car, int index) => Sx.View(
        style: () => Box(new Color(22, 42, 80, 90), CardBorder, 8).Over(
            Sx.Styles(
                width: 191,
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 7,
                paddingTop: 7,
                paddingBottom: 8,
                paddingLeft: 8,
                paddingRight: 8
            )
        ),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, alignItems: Align.Center, gapColumn: 4),
                children:
                [
                    Sx.View(
                        style: () => Sx.Styles(flexGrow: 1),
                        children: Label("#" + (index + 1), 12, UiThemes.EditorBlue, bold: true)
                    ),
                    Icon("▲", () => MoveCar(index, -1), "Campaign car up " + index),
                    Icon("▼", () => MoveCar(index, 1), "Campaign car down " + index),
                    Icon("×", () => RemoveCar(car), "Campaign car remove " + index, danger: true)
                ]
            ),
            GarageView.CarThumbnail(car),
            Paragraph(CarName(car), 13, Theme.TextPrimary, center: true),
            Sx.View(
                style: () => Sx.Styles(width: 100.Percent(), flexShrink: 0, justifyContent: Justify.Center, gapColumn: 5),
                children:
                [
                    Chip(
                        "Starter",
                        _draft.StartingCars.Contains(car),
                        on => Change(_draft with { StartingCars = Toggle(_draft.StartingCars, car, on) }),
                        "Campaign car starter " + index
                    ),
                    Chip(
                        "Random AI",
                        !_draft.AiExcluded.Contains(car),
                        on => Change(_draft with { AiExcluded = Toggle(_draft.AiExcluded, car, !on) }),
                        "Campaign car random " + index
                    )
                ]
            )
        ]
    );

    private static string[] Toggle(IReadOnlyList<string> list, string item, bool on)
        => on ? [.. list.Where(x => x != item), item] : [.. list.Where(x => x != item)];

    private void AddCar(string id)
    {
        if (_draft.Roster.Contains(id))
            return;

        Change(
            _draft with
            {
                Roster = [.. _draft.Roster, id],
                StartingCars = _draft.StartingCars.Count == 0 ? [id] : _draft.StartingCars,
                // Stages made before the roster existed have no pool yet.
                Stages =
                [
                    .. _draft.Stages.Select(stage => stage.Ai.Weakest.Length > 0
                        ? stage
                        : stage with { Ai = stage.Ai with { Weakest = id, Strongest = id } })
                ]
            }
        );
    }

    private void MoveCar(int index, int step)
    {
        var target = index + step;

        if (target < 0 || target >= _draft.Roster.Count)
            return;

        var roster = _draft.Roster.ToArray();
        (roster[index], roster[target]) = (roster[target], roster[index]);
        Change(_draft with { Roster = roster });
    }

    private void RemoveCar(string car)
    {
        var roster = _draft.Roster.Where(x => x != car).ToArray();

        Change(
            _draft with
            {
                Roster = roster,
                AiExcluded = Toggle(_draft.AiExcluded, car, false),
                StartingCars = Toggle(_draft.StartingCars, car, false),
                Stages =
                [
                    .. _draft.Stages.Select(stage => stage with
                        {
                            UnlocksCars = Toggle(stage.UnlocksCars, car, false),
                            Ai = stage.Ai with
                            {
                                Boss = stage.Ai.Boss == car ? null : stage.Ai.Boss,
                                BossName = stage.Ai.Boss == car ? null : stage.Ai.BossName,
                                Guaranteed = Toggle(stage.Ai.Guaranteed, car, false),
                                Weakest = stage.Ai.Weakest == car ? roster.FirstOrDefault() ?? "" : stage.Ai.Weakest,
                                Strongest = stage.Ai.Strongest == car ? roster.LastOrDefault() ?? "" : stage.Ai.Strongest
                            },
                            Drivers = stage.Drivers with
                            {
                                CarIds = Without(stage.Drivers.CarIds, car),
                                CarParameters = Without(stage.Drivers.CarParameters, car)
                            }
                        }
                    )
                ]
            }
        );
    }

    private static Dictionary<string, T> Without<T>(Dictionary<string, T> source, string key)
    {
        var copy = new Dictionary<string, T>(source, StringComparer.Ordinal);
        copy.Remove(key);

        return copy;
    }

    private static Dictionary<string, T> With<T>(Dictionary<string, T> source, string key, T value)
        => new(source, StringComparer.Ordinal) { [key] = value };

    // ── Stage list ────────────────────────────────────────────────────

    private Node StageList() => Sx.View(
        style: () => Box(new Color(12, 22, 42, 225), CardBorder, 10).Over(
            Sx.Styles(
                width: 270,
                flexShrink: 0,
                minHeight: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 10,
                paddingTop: 12,
                paddingBottom: 12,
                paddingLeft: 12,
                paddingRight: 6
            )
        ),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(flexShrink: 0, alignItems: Align.Center, gapColumn: 4, paddingRight: 6),
                children:
                [
                    Sx.View(
                        style: () => Sx.Styles(flexGrow: 1),
                        children: Label("STAGES", 13, UiThemes.EditorBlue, bold: true)
                    ),
                    Icon("▲", () => MoveStage(-1), "Campaign stage up"),
                    Icon("▼", () => MoveStage(1), "Campaign stage down"),
                    Icon("×", RemoveStage, "Campaign stage remove", danger: true),
                    Command("ADD", () => _picker.Open(AssetKind.Stage, AddStage), "Campaign add stage", primary: true)
                ]
            ),
            Sx.View(
                name: () => "Campaign stages",
                style: () => Sx.Styles(
                    flexGrow: 1,
                    minHeight: 0,
                    flexDirection: FlexDirection.Column,
                    overflow: Overflow.Scroll,
                    paddingRight: 8
                ),
                children: (Func<object?>)(() =>
                {
                    _ = _revision.Value;

                    return Column(_draft.Stages.Select(StageRow));
                })
            )
        ]
    );

    private Node StageRow(CampaignStage stage, int index)
    {
        var summary = GamemodeCatalog.DisplayName(stage.Gamemode);
        summary = $"{Shorten(summary)}  ·  {stage.Ai.Opponents} opponent{(stage.Ai.Opponents == 1 ? "" : "s")}";

        return Pressable(
            () =>
            {
                _stage.Value = index;
                if (_form is not null)
                    _form.ScrollTop = 0;
            },
            hot => Toggled(_stage.Value == index, hot, 7).Over(
                Sx.Styles(
                    width: 100.Percent(),
                    flexShrink: 0,
                    alignItems: Align.Center,
                    gapColumn: 10,
                    paddingTop: 7,
                    paddingBottom: 7,
                    paddingLeft: 8,
                    paddingRight: 8
                )
            ),
            "Campaign stage " + index,
            Sx.View(
                style: () => Sx.Styles(width: 20, flexShrink: 0, justifyContent: Justify.Center),
                children: Label((index + 1).ToString(CultureInfo.InvariantCulture), 14, UiThemes.EditorBlue, bold: true)
            ),
            Sx.View(
                style: () => Sx.Styles(
                    flexGrow: 1,
                    width: 0,
                    minWidth: 0,
                    flexDirection: FlexDirection.Column,
                    gapRow: 1
                ),
                children:
                [
                    Paragraph(StageTitle(stage), 13, Theme.TextPrimary),
                    Paragraph(summary),
                    stage.Ai.Boss is { } boss ? Paragraph(
                        "Boss: " + (stage.Ai.BossName ?? CarName(boss)),
                        11,
                        Theme
                            .Warning
                    ) : null
                ]
            )
        );
    }

    private void AddStage(string id, string title)
    {
        if (_draft.Stages.Any(stage => stage.Stage == id))
        {
            _status.Value = "That stage is already in the campaign.";

            return;
        }

        var added = new CampaignStage(
            id,
            "nfmm/pvp",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["constraint"] = "both" },
            [],
            [],
            new CampaignAi(
                4,
                null,
                null,
                [],
                _draft.Roster.FirstOrDefault() ?? "",
                _draft.Roster.LastOrDefault() ?? "",
                1,
                10,
                10,
                0.8f
            ),
            new CampaignDrivers(CampaignDrivers.DefaultId, [], [], [])
        )
        {
            Title = title
        };
        var stages = _draft.Stages.ToList();

        if (stages.Count > 0)
            stages[^1] = stages[^1] with { UnlocksStages = [.. stages[^1].UnlocksStages, id] };

        stages.Add(added);
        Change(_draft with { Stages = stages, StartingStages = _draft.StartingStages.Count == 0 ? [id] : _draft.StartingStages });
        _stage.Value = stages.Count - 1;
    }

    private void MoveStage(int step)
    {
        var index = _stage.Value;
        var target = index + step;

        if (index < 0 || index >= _draft.Stages.Count || target < 0 || target >= _draft.Stages.Count)
            return;

        var stages = _draft.Stages.ToArray();
        (stages[index], stages[target]) = (stages[target], stages[index]);
        Change(_draft with { Stages = stages });
        _stage.Value = target;
    }

    private void RemoveStage()
    {
        if (SelectedStage is not { } removed)
            return;

        Change(
            _draft with
            {
                StartingStages = Toggle(_draft.StartingStages, removed.Stage, false),
                Stages =
                [
                    .. _draft.Stages.Where(stage => stage.Stage != removed.Stage)
                    .Select(stage => stage with { UnlocksStages = Toggle(stage.UnlocksStages, removed.Stage, false) })
                ]
            }
        );
        _stage.Value = Math.Clamp(_stage.Value, 0, Math.Max(0, _draft.Stages.Count - 1));
    }

    private void Update(CampaignStage stage, bool rebuild = true)
    {
        var index = _stage.Value;
        var stages = _draft.Stages.ToArray();

        if (index < 0 || index >= stages.Length)
            return;

        stages[index] = stage;
        Change(_draft with { Stages = stages }, rebuild);
    }

    private void ChangeStageId(string id, string title)
    {
        if (SelectedStage is not { } old)
            return;

        if (id != old.Stage && _draft.Stages.Any(stage => stage.Stage == id))
        {
            _status.Value = "That stage is already in the campaign.";

            return;
        }

        string Renamed(string stage) => stage == old.Stage ? id : stage;

        Change(
            _draft with
            {
                StartingStages = [.. _draft.StartingStages.Select(Renamed)],
                Stages =
                [
                    .. _draft.Stages.Select(stage => stage.Stage == old.Stage
                        ? stage with { Stage = id, Title = title }
                        : stage with { UnlocksStages = [.. stage.UnlocksStages.Select(Renamed)] })
                ]
            }
        );
    }

    // ── Stage tab ─────────────────────────────────────────────────────

    private Node NoStages(string hint) => Card(
        "NO STAGES YET",
        hint,
        [Flow(
            [Command(
                "ADD A STAGE",
                () => _picker.Open(AssetKind.Stage, AddStage),
                "Campaign add first stage",
                primary: true
            )]
        )],
        wide: true
    );

    private IEnumerable<Node?> StageForm()
    {
        if (SelectedStage is not { } stage)
        {
            yield return NoStages("Each new stage is unlocked by winning the one before it. You can rewire that later.");

            yield break;
        }

        var ai = stage.Ai;

        yield return Card(
            "STAGE",
            null,
            [
                // Read the stage again on each keystroke: the form is not rebuilt while typing.
                Line(
                    "Title",
                    Input(
                        stage.Title ?? "",
                        value => Update(SelectedStage!with { Title = value.Length > 0 ? value : null }, rebuild: false),
                        StageTitle(stage with { Title = null })
                    )
                ),
                Line(
                    "File",
                    Value(Shorten(stage.Stage)),
                    Command("CHANGE", () => _picker.Open(AssetKind.Stage, ChangeStageId), "Campaign change stage")
                ),
                Line(
                    "Availability",
                    Flow(
                        [
                            Chip(
                                "Open from the start",
                                _draft.StartingStages.Contains(stage.Stage),
                                on => Change(_draft with { StartingStages = Toggle(_draft.StartingStages, stage.Stage, on) }),
                                "Campaign stage open"
                            )
                        ]
                    )
                )
            ]
        );
        yield return Card(
            "GAMEMODE",
            null,
            [
                Line(
                    "Mode",
                    Value(Shorten(GamemodeCatalog.DisplayName(stage.Gamemode))),
                    Command(
                        "CHANGE",
                        () => _picker.Open(
                            AssetKind.Gamemode,
                            (id, _) => ChangeGamemode(id),
                            refuse: GamemodeCatalog.SingleplayerRefusal
                        ),
                        "Campaign change gamemode"
                    )
                ),
                .. GamemodeFields(stage.Gamemode)
                .Where(field => field.IsVisible(name => stage.Config.GetValueOrDefault(name)))
                .Select(field => Line(
                        field.Label,
                        Select(
                            stage.Config.GetValueOrDefault(field.Name) ?? "",
                            [("", "Default"), .. field.Choices.Select(choice => (choice.Value, choice.Label))],
                            value => Update(
                                stage with
                                    {
                                        Config = value.Length == 0
                                            ? Without(stage.Config, field.Name)
                                            : With(stage.Config, field.Name, value)
                                    }
                            ),
                            "Campaign rule " + field.Name
                        )
                    )
                    )
            ]
        );
        yield return Card(
            "WINNING UNLOCKS",
            "Click the stages and cars a win gives the player.",
            [
                _draft.Stages.Count > 1
                    ? Flow(
                        _draft.Stages.Select((other, index) => (other, index))
                            .Where(entry => entry.other.Stage != stage.Stage)
                            .Select(entry => Chip(
                                    $"{entry.index + 1}. {StageTitle(entry.other)}",
                                    stage.UnlocksStages.Contains(entry.other.Stage),
                                    on => Update(
                                        stage with { UnlocksStages = Toggle(stage.UnlocksStages, entry.other.Stage, on) }
                                    ),
                                    "Campaign unlock stage " + entry.index
                                )
                            )
                    )
                : null,
                CarTiles(
                    "unlock",
                    stage.UnlocksCars,
                    cars => Update(stage with { UnlocksCars = cars })
                )
            ],
            wide: true
        );

        (string, string)[] cars = [.. _draft.Roster.Select(car => (car, CarName(car)))];

        yield return Card(
            "OPPONENTS",
            null,
            [
                Line(
                    "Count",
                    Select(
                        ai.Opponents.ToString(CultureInfo.InvariantCulture),
                        [
                            .. Enumerable.Range(0, CampaignValidator.MaxOpponents + 1)
                            .Select(n => n.ToString(CultureInfo.InvariantCulture))
                            .Select(n => (n, n))
                        ],
                        value => Update(
                            stage with { Ai = ai with { Opponents = int.Parse(value, CultureInfo.InvariantCulture) } }
                        ),
                        "Campaign opponents"
                    )
                ),
                Line(
                    "Boss car",
                    Select(
                        ai.Boss ?? "",
                        [("", "None"), .. cars],
                        value => Update(stage with { Ai = ai with { Boss = value.Length > 0 ? value : null } }),
                        "Campaign boss"
                    )
                ),
                Line(
                    "Boss name",
                    Input(
                        ai.BossName ?? "",
                        value => Update(
                            SelectedStage!with
                            {
                                Ai = SelectedStage!.Ai with { BossName = value.Length > 0 ? value : null }
                            },
                            rebuild: false
                        ),
                        "Optional"
                    )
                )
            ]
        );
        yield return Card(
            "RANDOM OPPONENTS",
            "The remaining places are drawn from this part of the roster.",
            [
                Line(
                    "Weakest",
                    Select(ai.Weakest, cars, value => Update(stage with { Ai = ai with { Weakest = value } }), "Campaign weakest")
                ),
                Line(
                    "Strongest",
                    Select(
                        ai.Strongest,
                        cars,
                        value => Update(stage with { Ai = ai with { Strongest = value } }),
                        "Campaign strongest"
                    )
                )
            ]
        );
        yield return Card(
            "ALWAYS PRESENT",
            "These cars race on this stage every time.",
            [CarTiles("guaranteed", ai.Guaranteed, picked => Update(stage with { Ai = ai with { Guaranteed = picked } }))],
            wide: true
        );
        yield return Card(
            "DRAW WEIGHTING",
            "A higher level draws stronger cars more often; the original campaigns use the stage number.",
            [
                Flow(
                    [
                        Number("Level", ai.Level, (a, v) => a with { Level = v }),
                        Number("Draw divisor", ai.DrawDivisor, (a, v) => a with { DrawDivisor = v }),
                        Number("Cull divisor", ai.CullDivisor, (a, v) => a with { CullDivisor = v }),
                        Number("Most culled", ai.MaxCull, (a, v) => a with { MaxCull = v })
                    ],
                    12
                )
            ],
            wide: true
        );
    }

    private Node CarTiles(string scope, IReadOnlyList<string> picked, Action<string[]> set) => _draft.Roster.Count == 0
        ? Paragraph("Add cars to the roster in the CAMPAIGN tab first.")
        : Flow(
            _draft.Roster.Select((car, index) => CarTile(
                    car,
                    picked.Contains(car),
                    on => set(Toggle(picked, car, on)),
                    $"Campaign {scope} car {index}"
                )
            )
        );

    private Node Number(string label, float value, Func<CampaignAi, float, CampaignAi> set) => Sx.View(
        style: () => Sx.Styles(width: 150, flexGrow: 1, minWidth: 0, flexDirection: FlexDirection.Column, gapRow: 4),
        children:
        [
            Label(label, 12, EditorPalette.TextBlue),
            Input(
                value.ToString(CultureInfo.InvariantCulture),
                text =>
                {
                    if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                        && float.IsFinite(parsed))
                        Update(SelectedStage!with { Ai = set(SelectedStage!.Ai, parsed) }, rebuild: false);
                }
            )
        ]
    );

    private IReadOnlyList<GamemodeConfigField> GamemodeFields(string gamemode)
    {
        if (_gamemodeFields.TryGetValue(gamemode, out var cached))
            return cached;

        IReadOnlyList<GamemodeConfigField> fields;

        try
        {
            fields =
            [
                .. GamemodeCatalog.ConfigFields(gamemode)
                .Where(field => field.Name != MultiplayerCarRestriction.RuleName && field.Name != LagPredictionRule.RuleName)
            ];
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not read the settings of '{gamemode}': {ex.Message}");

            return [];
        }

        return _gamemodeFields[gamemode] = fields;
    }

    private void ChangeGamemode(string id)
    {
        if (SelectedStage is not { } stage || stage.Gamemode == id)
            return;

        Update(
            stage with
            {
                Gamemode = id,
                Config = new Dictionary<string, string>(StringComparer.Ordinal),
                Ai = id == "nfmm/rocket" ? stage.Ai with { Opponents = 0 } : stage.Ai
            }
        );
    }
}
