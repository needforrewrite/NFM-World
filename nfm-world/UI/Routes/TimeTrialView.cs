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
            case Key.Up:
            case Key.Down:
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
            case Key.C:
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
            style: () => Sx.Styles(
                width: 100.Percent(),
                height: 100.Percent(),
                gapColumn: 12,
                paddingTop: 16,
                paddingBottom: 16,
                paddingLeft: 16,
                paddingRight: 16
            ),
            children: [StageBrowser(state, actions), StagePreview(state, actions), Leaderboard(state, actions)]
        );

    private static Styles Panel()
        => Sx.Styles(
            flexDirection: FlexDirection.Column,
            gapRow: 8,
            paddingTop: 12,
            paddingBottom: 12,
            paddingLeft: 12,
            paddingRight: 12,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderRadius: 8,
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
            style: () => Panel().Over(Sx.Styles(width: 23.Percent(), maxWidth: 250, flexShrink: 0, minHeight: 0)),
            children:
            [
                Title(() => "TIME TRIALS", 22),
                Sx.View(children:
                [
                    SourceTab(state, actions, false, "Built-in", "Time trial source stock"),
                    SourceTab(state, actions, true, "Archive", "Time trial source online")
                ]),
                SearchBox(state, actions),
                list,
                Button.Create(() => "← Back", actions.Back, variant: ButtonVariant.Ghost, size: ButtonSize.Sm)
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
                FocusManager.ClearFocus();
                actions.StageSelected(stage.Id);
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

    private static Node StagePreview(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial stage preview",
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                minWidth: 0,
                justifyContent: Justify.SpaceBetween,
                gapRow: 8
            ),
            children:
            [
                Sx.View(
                    style: () => Panel().Over(Sx.Styles(
                        alignSelf: Align.FlexStart,
                        maxWidth: 100.Percent(),
                        gapRow: 3,
                        flexShrink: 0
                    )
                    ),
                    children:
                    [
                        Title(() => state.StageName.Value.Length > 0 ? state.StageName.Value : "Choose a stage", 27),
                        Sx.Show(() => state.StageAuthor.Value.Length > 0, () => Note(() => $"By {state.StageAuthor.Value}")),
                        Sx.Show(() => state.StageLoading.Value || state.StageReady.Value, () => Note(() =>
                            state.StageLoading.Value ? "Loading stage…" : state.Laps.Value == 1 ? "1 lap" : $"{state.Laps.Value} laps"))
                    ]
                ),
                RunCard(state, actions)
            ]
        );

    private static Node RunCard(TimeTrialState state, Actions actions)
        => Sx.View(
            style: () => Panel().Over(Sx.Styles(flexShrink: 0)),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(gapColumn: 12),
                    children:
                    [
                        TimeStat("Personal best", () => state.Ghosts.Value.FirstOrDefault(row => row.Local)?.Time),
                        TimeStat("World record", () => state.Ghosts.Value.FirstOrDefault(row => !row.Local)?.Time)
                    ]
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Column,
                        gapRow: 3,
                        paddingTop: 8,
                        borderTop: 1,
                        borderColor: Theme.MenuBorder
                    ),
                    children:
                    [
                        Note(() => "Car"),
                        Sx.Text(
                            style: () => Sx.WrappingText(
                                fontSize: 15,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Theme.MenuTextBlue
                            ),
                            text: () => state.CarName.Value.Length > 0 ? state.CarName.Value : "Choose a car"
                        )
                    ]
                ),
                Sx.Show(() => state.Status.Value.Length > 0, () => Note(() => state.Status.Value, Theme.Warning)),
                Sx.View(
                    style: () => Sx.Styles(gapColumn: 8, gapRow: 6, flexWrap: Wrap.Wrap),
                    children:
                    [
                        Button.Create(
                            () => "Change car",
                            actions.ChangeCar,
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(flexGrow: 1, minHeight: 30),
                            name: () => "Time trial change car"
                        ),
                        Button.Create(
                            () => "Start trial",
                            () => { if (state.CanRace) actions.Play(); },
                            variant: ButtonVariant.Primary,
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(
                                flexGrow: 1,
                                minHeight: 30,
                                backgroundColor: state.CanRace ? Theme.MenuHighlight : Theme.Surface,
                                borderColor: state.CanRace ? Theme.MenuBlue : Theme.SurfaceBorder
                            ),
                            textStyle: () => Sx.TextStyles(foregroundColor: state.CanRace ? Theme.TextPrimary : Theme.MenuDim),
                            name: () => "Time trial race"
                        )
                    ]
                ),
                Note(() => "↑ ↓ Stage  ·  C Car  ·  Enter Start  ·  Esc Back")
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
            style: () => Panel().Over(Sx.Styles(width: 30.Percent(), maxWidth: 326, flexShrink: 0, minHeight: 0)),
            children:
            [
                Title(() => "LEADERBOARD", 19),
                Note(() => $"Ghosts selected · {state.SelectedGhosts.Value}/{state.MaxGhosts.Value}"),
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
