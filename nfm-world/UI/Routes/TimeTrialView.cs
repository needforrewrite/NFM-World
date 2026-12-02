using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public sealed record TimeTrialStageOption(string Id, string Label, string? Subtitle = null);

public sealed record TimeTrialGhostRow(
    int Id,
    string Username,
    int TotalTicks,
    bool Selected,
    bool Local = false,
    int Rank = 0
)
{
    public string Time => TimeSpan.FromSeconds(TotalTicks / (double)Physics.TargetTps).ToString(@"m\:ss\.fff");
}

public sealed class TimeTrialState
{
    public Signal<IReadOnlyList<TimeTrialStageOption>> Stages { get; } = new([]);
    public Signal<string> Search { get; } = new("");
    public Signal<bool> OnlineSource { get; } = new(false);
    public Signal<bool> StagesLoading { get; } = new(false);
    public Signal<bool> HasMoreStages { get; } = new(false);
    public Signal<string> SearchStatus { get; } = new("");
    public Signal<bool> StagePickerOpen { get; } = new(false);
    public Signal<string> SelectedStage { get; } = new("");
    public Signal<string> StageName { get; } = new("");
    public Signal<string> StageAuthor { get; } = new("");
    public Signal<int> Laps { get; } = new(0);
    public Signal<bool> StageReady { get; } = new(false);
    public Signal<bool> StageLoading { get; } = new(false);

    public Signal<string> CarName { get; } = new("");
    public Signal<bool> Working { get; } = new(false);
    public Signal<string> Status { get; } = new("");
    public Signal<IReadOnlyList<TimeTrialGhostRow>> Ghosts { get; } = new([]);
    public Signal<string> BoardStatus { get; } = new("");
    public Signal<bool> BoardBusy { get; } = new(false);
    public Signal<int> SelectedGhosts { get; } = new(0);
    public Signal<int> MaxGhosts { get; } = new(5);

    public bool CanRace => StageReady.Value && CarName.Value.Length > 0 && !Working.Value && !BoardBusy.Value;
}

public static class TimeTrialView
{
    public sealed record Actions(
        Action<string> StageSelected,
        Action<string> SearchChanged,
        Action<string> OnlineSearch,
        Action MoreStages,
        Action<bool> SourceSelected,
        Action ChangeCar,
        Action<int> ToggleGhost,
        Action<int> WatchGhost,
        Action Play,
        Action Back
    );

    public static bool HandleKey(TimeTrialState state, Actions actions, Key key)
    {
        if (FocusManager.FocusedNode is TextInput or TextArea)
        {
            if (key != Key.Escape)

                return false;

            FocusManager.ClearFocus();

            return true;
        }

        switch (key)
        {
            case Key.Tab:
                ShowStagePicker(state, !state.StagePickerOpen.Value);

                return true;
            case Key.Up when state.StagePickerOpen.Value:
            case Key.Down when state.StagePickerOpen.Value:
            {
                var stages = state.Stages.Value;

                if (stages.Count == 0)

                    return true;

                var index = stages.ToList().FindIndex(stage => stage.Id == state.SelectedStage.Value);
                var next = index < 0 ? (key == Key.Down ? 0 : stages.Count - 1)
                    : (index + (key == Key.Down ? 1 : -1) + stages.Count) % stages.Count;
                actions.StageSelected(stages[next].Id);

                return true;
            }
            case Key.Enter when state.StagePickerOpen.Value:
            case Key.Escape when state.StagePickerOpen.Value:
                ShowStagePicker(state, false);

                return true;
            case Key.C:
                ShowStagePicker(state, false);
                actions.ChangeCar();

                return true;
            case Key.Enter:
                if (state.CanRace)
                    actions.Play();

                return true;
            case Key.Escape:
                actions.Back();

                return true;
            default:

                return false;
        }
    }

    public static Node Build(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial hub",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
            children:
            [
                StageHeading(state, actions),
                Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: 0,
                        bottom: 0,
                        width: 46.Percent(),
                        maxWidth: 350,
                        maxHeight: 65.Percent(),
                        flexDirection: FlexDirection.Column,
                        gapRow: 4
                    ),
                    children:
                    [
                        Sx.Show(() => state.StagePickerOpen.Value, () => StageBrowser(state, actions)),
                        RunCard(state, actions)
                    ]
                ),
                Leaderboard(state, actions)
            ]
        );

    private static void ShowStagePicker(TimeTrialState state, bool show)
    {
        FocusManager.ClearFocus();
        state.StagePickerOpen.Value = show;
    }

    private static Styles Panel()
        => Sx.Styles(
            flexDirection: FlexDirection.Column,
            gapRow: 6,
            paddingTop: 10,
            paddingBottom: 10,
            paddingLeft: 12,
            paddingRight: 12,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderRadius: 4,
            backgroundColor: Theme.MenuPanel,
            borderColor: Theme.MenuBorder
        );

    private static Node StageBrowser(TimeTrialState state, Actions actions)
    {
        var list = new ScrollView
        {
            Name = "Time trial stage list",
            Styles = Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                paddingRight: 8,
                gapRow: 2
            )
        };
        list.AddChild(Sx.For(() => state.Stages.Value, (stage, _) => StageRow(state, actions, stage)));
        list.AddChild(Sx.Show(() => state.StagesLoading.Value, () => Note(() => "Loading stages…")));
        list.AddChild(Sx.Show(
            () => !state.StagesLoading.Value && state.SearchStatus.Value.Length > 0,
            () => Note(() => state.SearchStatus.Value, Theme.Warning)
        ));
        list.AddChild(Sx.Show(
            () => state.HasMoreStages.Value && !state.StagesLoading.Value,
            () => Button.Create(
                () => "More stages",
                actions.MoreStages,
                size: ButtonSize.Sm,
                style: () => Sx.Styles(flexShrink: 0)
            )
        ));
        list.AddChild(Sx.Show(
            () => !state.StagesLoading.Value && !state.HasMoreStages.Value
                  && state.SearchStatus.Value.Length == 0 && state.Stages.Value.Count == 0,
            () => Note(() => "No stages found.")
        ));

        return Sx.View(
            name: () => "Time trial stages",
            style: () => Panel().Over(Sx.Styles(height: 282, flexShrink: 1, minHeight: 0)),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, justifyContent: Justify.SpaceBetween, flexShrink: 0),
                    children:
                    [
                        Title(() => "Choose stage", 16),
                        Button.Create(
                            () => "Close",
                            () => ShowStagePicker(state, false),
                            variant: ButtonVariant.Ghost,
                            size: ButtonSize.Sm,
                            name: () => "Time trial close stages"
                        )
                    ]
                ),
                Sx.View(children:
                [
                    SourceTab(state, actions, false, "Built-in", "Time trial source stock"),
                    SourceTab(state, actions, true, "Archive", "Time trial source online")
                ]),
                SearchBox(state, actions),
                list
            ]
        );
    }

    private static Node SourceTab(TimeTrialState state, Actions actions, bool online, string label, string name)
        => MenuTab.Create(
            () => label,
            () => state.OnlineSource.Value == online,
            () => actions.SourceSelected(online),
            name: () => name,
            keyboardNavigation: false,
            style: () => Sx.Styles(
                minWidth: 0,
                width: 0,
                flexGrow: 1,
                paddingLeft: 4,
                paddingRight: 4,
                paddingTop: 6,
                paddingBottom: 8
            ),
            textStyle: () => Sx.TextStyles(fontSize: 11)
        );

    private static Node SearchBox(TimeTrialState state, Actions actions)
        => Sx.TextInput(
            style: () => Sx.Styles(
                width: 100.Percent(),
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 8,
                paddingRight: 8,
                backgroundColor: Theme.MenuFill,
                borderColor: Theme.MenuBorder,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderRadius: 4,
                flexShrink: 0
            ),
            textStyle: () => Sx.TextStyles(fontSize: 11, foregroundColor: Theme.TextPrimary),
            text: () => state.Search.Value,
            onchange: actions.SearchChanged,
            placeholder: () => state.OnlineSource.Value ? "Search Archive (Enter)" : "Search stages…",
            onsubmit: query =>
            {
                if (state.OnlineSource.Value)
                    actions.OnlineSearch(query);
            }
        );

    private static Node StageRow(TimeTrialState state, Actions actions, TimeTrialStageOption stage)
    {
        var row = new SelectedStageRow(state, stage.Id) { Styles = Sx.Styles(flexShrink: 0) };
        var hovered = new Signal<bool>(false);
        bool Selected() => state.SelectedStage.Value == stage.Id;
        row.AddChild(Sx.View(
            name: () => "Time trial stage " + stage.Id,
            style: () => Sx.Styles(
                width: 100.Percent(),
                flexDirection: FlexDirection.Column,
                gapRow: 2,
                borderLeft: 3,
                borderColor: Selected() ? Theme.MenuBlue : Theme.Transparent,
                paddingTop: 7,
                paddingBottom: 7,
                paddingLeft: 7,
                paddingRight: 4,
                backgroundColor: Selected() ? Theme.MenuHighlight : hovered.Value ? Theme.MenuFill : Theme.Transparent
            ),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: _ =>
            {
                actions.StageSelected(stage.Id);
                ShowStagePicker(state, false);
            },
            children:
            [
                Sx.Text(
                    style: () => Sx.WrappingText(
                        fontSize: 12,
                        foregroundColor: Selected() ? Theme.TextPrimary : Theme.MenuTextBlue
                    ),
                    text: () => stage.Label
                ),
                Sx.Show(() => stage.Subtitle is { Length: > 0 }, () => Note(() => stage.Subtitle!))
            ]
        ));

        return row;
    }

    private sealed class SelectedStageRow(TimeTrialState state, string id) : View
    {
        private bool _selected;

        protected override bool OnPostLayout()
        {
            var selected = state.SelectedStage.Value == id;
            if (selected && !_selected)
                ScrollIntoView();
            _selected = selected;

            return base.OnPostLayout();
        }
    }

    private static Node StageHeading(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial stage preview",
            style: () => Panel().Over(Sx.Styles(
                position: Position.Absolute,
                left: 0,
                top: 0,
                width: 49.Percent(),
                maxWidth: 430,
                gapRow: 4
            )),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, justifyContent: Justify.SpaceBetween),
                    children:
                    [
                        Title(() => "Time trials", 15),
                        Button.Create(
                            () => "← Back",
                            actions.Back,
                            variant: ButtonVariant.Ghost,
                            size: ButtonSize.Sm,
                            name: () => "Time trial back"
                        )
                    ]
                ),
                Title(() => state.StageName.Value.Length > 0 ? state.StageName.Value : "Choose a stage", 25),
                Sx.Show(
                    () => state.StageLoading.Value || state.StageReady.Value || state.StageAuthor.Value.Length > 0,
                    () => Note(() => StageDetails(state))
                )
            ]
        );

    private static string StageDetails(TimeTrialState state)
    {
        if (state.StageLoading.Value)

            return "Loading stage…";

        var author = state.StageAuthor.Value;
        var laps = state.Laps.Value;
        var distance = laps == 1 ? "1 lap" : $"{laps} laps";

        if (!state.StageReady.Value)

            return author.Length > 0 ? $"By {author}" : "";

        return author.Length == 0 ? distance : $"{distance}  ·  By {author}";
    }

    private static Node RunCard(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial controls",
            style: () => Panel().Over(Sx.Styles(flexShrink: 0)),
            children:
            [
                Sx.Show(
                    () => state.CarName.Value.Length > 0,
                    () => Sx.Text(
                        style: () => Sx.WrappingText(
                            fontSize: 13,
                            fontStyle: FontStyle.Bold,
                            foregroundColor: Theme.MenuTextBlue
                        ),
                        text: () => state.CarName.Value
                    )
                ),
                Sx.Show(() => state.Status.Value.Length > 0, () => Note(() => state.Status.Value, Theme.Warning)),
                Sx.View(
                    style: () => Sx.Styles(gapColumn: 6, gapRow: 4, flexWrap: Wrap.Wrap),
                    children:
                    [
                        Button.Create(
                            () => "Change stage",
                            () => ShowStagePicker(state, !state.StagePickerOpen.Value),
                            active: () => state.StagePickerOpen.Value,
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(flexGrow: 1, minHeight: 28),
                            name: () => "Time trial change stage"
                        ),
                        Button.Create(
                            () => "Change car",
                            () =>
                            {
                                ShowStagePicker(state, false);
                                actions.ChangeCar();
                            },
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(flexGrow: 1, minHeight: 28),
                            name: () => "Time trial change car"
                        )
                    ]
                ),
                Button.Create(
                    () => "Start trial",
                    () =>
                    {
                        if (state.CanRace)
                            actions.Play();
                    },
                    variant: ButtonVariant.Primary,
                    size: ButtonSize.Sm,
                    style: () => Sx.Styles(
                        minHeight: 30,
                        backgroundColor: state.CanRace ? Theme.MenuHighlight : Theme.Surface,
                        borderColor: state.CanRace ? Theme.MenuBlue : Theme.SurfaceBorder
                    ),
                    textStyle: () => Sx.TextStyles(foregroundColor: state.CanRace ? Theme.TextPrimary : Theme.MenuDim),
                    name: () => "Time trial race"
                ),
                Note(() => "Tab Stage  ·  C Car  ·  Enter Start")
            ]
        );

    private static Node TimeStat(string label, Func<string?> value)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 2, width: 0, flexGrow: 1, minWidth: 0),
            children:
            [
                Note(() => label),
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 19, fontStyle: FontStyle.Bold, foregroundColor: Theme.TextPrimary),
                    text: () => value() ?? "—"
                )
            ]
        );

    private static Node Leaderboard(TimeTrialState state, Actions actions)
    {
        var list = new ScrollView
        {
            Styles = Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                paddingRight: 8,
                gapRow: 3
            )
        };
        list.AddChild(Sx.Show(() => state.BoardBusy.Value, () => Note(() => "Loading times…")));
        list.AddChild(Sx.Show(() => state.BoardStatus.Value.Length > 0, () => Note(() => state.BoardStatus.Value, Theme
            .Warning
        )
        )
        );
        list.AddChild(Sx.Show(
            () => state.StageReady.Value && state.CarName.Value.Length > 0 && !state.BoardBusy.Value
                  && state.BoardStatus.Value.Length == 0 && !state.Ghosts.Value.Any(row => !row.Local),
            () => Note(() => "No posted times yet.")
        ));
        list.AddChild(Sx.For(() => state.Ghosts.Value, (ghost, _) => GhostRow(ghost, actions)));

        return Sx.View(
            name: () => "Time trial leaderboard",
            style: () => Panel().Over(Sx.Styles(
                position: Position.Absolute,
                right: 0,
                top: 0,
                width: 43.Percent(),
                maxWidth: 305,
                maxHeight: 62.Percent(),
                minHeight: 0
            )),
            children:
            [
                Title(() => "Leaderboard", 17),
                Sx.Show(
                    () => state.Ghosts.Value.Count > 0,
                    () => Sx.View(
                        style: () => Sx.Styles(gapColumn: 8, flexShrink: 0),
                        children:
                        [
                            TimeStat("Personal best", () => state.Ghosts.Value.FirstOrDefault(row => row.Local)?.Time),
                            TimeStat("World record", () => state.Ghosts.Value.FirstOrDefault(row => !row.Local)?.Time)
                        ]
                    )
                ),
                Sx.Show(
                    () => state.Ghosts.Value.Count > 0,
                    () => Note(() => $"{state.SelectedGhosts.Value}/{state.MaxGhosts.Value} ghosts selected")
                ),
                list
            ]
        );
    }

    private static Node GhostRow(TimeTrialGhostRow ghost, Actions actions)
        => Sx.View(
            name: () => "Time trial ghost " + ghost.Id,
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexShrink: 0,
                gapRow: 3,
                paddingTop: 5,
                paddingBottom: 5,
                paddingLeft: 6,
                paddingRight: 6,
                borderLeft: 2,
                borderColor: ghost.Selected ? Theme.MenuBlue : Theme.Transparent,
                backgroundColor: ghost.Selected ? Theme.MenuFill : Theme.Surface
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 6),
                    children:
                    [
                        Sx.Show(() => !ghost.Local, () => Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Theme.MenuDim),
                            layout: () => Sx.Styles(width: 20, flexShrink: 0),
                            text: () => ghost.Rank.ToString()
                        )),
                        Sx.Text(
                            style: () => Sx.WrappingText(
                                fontSize: 12,
                                foregroundColor: ghost.Local ? Theme.MenuTextBlue : Theme.TextPrimary
                            ),
                            layout: () => Sx.Styles(flexGrow: 1, minWidth: 0),
                            text: () => ghost.Username
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Theme.MenuTextBlue
                            ),
                            layout: () => Sx.Styles(flexShrink: 0),
                            text: () => ghost.Time
                        )
                    ]
                ),
                Sx.View(
                    style: () => Sx.Styles(justifyContent: Justify.FlexEnd, gapColumn: 4, flexWrap: Wrap.Wrap),
                    children:
                    [
                        Button.Create(
                            () => ghost.Selected ? "✓ Ghost" : "+ Ghost",
                            () => actions.ToggleGhost(ghost.Id),
                            active: () => ghost.Selected,
                            size: ButtonSize.Sm,
                            textStyle: () => Sx.TextStyles(fontSize: 10),
                            name: () => "Time trial toggle ghost " + ghost.Id
                        ),
                        Button.Create(
                            () => "Watch",
                            () => actions.WatchGhost(ghost.Id),
                            variant: ButtonVariant.Ghost,
                            size: ButtonSize.Sm,
                            textStyle: () => Sx.TextStyles(fontSize: 10),
                            name: () => "Time trial watch ghost " + ghost.Id
                        )
                    ]
                )
            ]
        );

    private static Node Title(Func<string> text, float size)
        => Sx.Text(
            style: () => Sx.WrappingText(fontSize: size, fontFamily: FontFamily.Adventure, foregroundColor: Theme.MenuBlue),
            layout: () => Sx.Styles(flexShrink: 0),
            text: text
        );

    private static Node Note(Func<string> text, Color? color = null)
        => Sx.Text(
            style: () => Sx.WrappingText(fontSize: 10, foregroundColor: color ?? Theme.MenuDim),
            layout: () => Sx.Styles(flexShrink: 0),
            text: text
        );
}
