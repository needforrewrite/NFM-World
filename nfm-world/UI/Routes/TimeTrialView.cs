using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

/// <summary>One stage the time-trial hub can open.</summary>
public sealed record TimeTrialStageOption(string Id, string Label, string? Subtitle = null);

/// <summary>One car; a board belongs to the exact stage/car pair.</summary>
public sealed record TimeTrialCarOption(string Id, string Label);

/// <summary>One row of the selected board, local best included as id -1.</summary>
public sealed record TimeTrialGhostRow(
    int Id,
    string Username,
    int TotalTicks,
    DateTimeOffset? CreatedAt,
    bool Selected,
    bool Local = false
)
{
    public string Time => TimeSpan.FromSeconds(TotalTicks / (double)Physics.TargetTps).ToString(@"m\:ss\.fff");
    public string Date => CreatedAt?.ToString("yyyy-MM-dd") ?? "";
}

/// <summary>Reactive state the time-trial hub renders; the phase owns and writes it.</summary>
public sealed class TimeTrialState
{
    public Signal<IReadOnlyList<TimeTrialStageOption>> Stages { get; } = new([]);
    public Signal<string> Search { get; } = new("");
    public Signal<bool> OnlineSource { get; } = new(false);
    public Signal<bool> Busy { get; } = new(false);
    public Signal<string> Status { get; } = new("");
    public Signal<string> SelectedStage { get; } = new("");
    public Signal<string> StageName { get; } = new("");
    public Signal<string> StageHint { get; } = new("Choose a stage.");

    public Signal<IReadOnlyList<TimeTrialCarOption>> Cars { get; } = new([]);
    public Signal<string> SelectedCar { get; } = new("");
    public Signal<string> CarName { get; } = new("");

    public Signal<IReadOnlyList<TimeTrialGhostRow>> Ghosts { get; } = new([]);
    public Signal<string> BoardStatus { get; } = new("");
    public Signal<bool> BoardBusy { get; } = new(false);
    public Signal<bool> HasBoard { get; } = new(false);
    public Signal<int> SelectedGhosts { get; } = new(0);
    public Signal<int> MaxGhosts { get; } = new(5);
}

/// <summary>
/// The one-screen time-trial hub: stage on the left, the selected car's top times in the middle,
/// ghost selection in the rows, and the car picker along the bottom. Everything a run needs is on
/// this screen, in the same blue menu language as the garage and settings.
/// </summary>
public static class TimeTrialView
{
    public sealed record Actions(
        Action<string> StageSelected,
        Action<string> SearchChanged,
        Action<string> OnlineSearch,
        Action<bool> SourceSelected,
        Action<string> CarSelected,
        Action<int> ToggleGhost,
        Action<int> WatchGhost,
        Action Play,
        Action Back
    );

    private static readonly Color Panel = Theme.MenuPanel;
    private static readonly Color Border = Theme.MenuBorder;
    private static readonly Color Fill = Theme.MenuFill;
    private static readonly Color Highlight = Theme.MenuHighlight;
    private static readonly Color TextBlue = Theme.MenuTextBlue;
    private static readonly Color Dim = Theme.MenuDim;

    public static bool HandleKey(TimeTrialState state, Actions actions, Key key)
    {
        if (FocusManager.FocusedNode is TextInput or TextArea)
        {
            if (key != Key.Escape)

                return false;

            FocusManager.ClearFocus();
            state.Search.Value = "";
            actions.SearchChanged("");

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
            case Key.Left:
            case Key.Right:
            {
                var cars = state.Cars.Value;

                if (cars.Count == 0)

                    return true;

                var index = cars.ToList().FindIndex(car => car.Id == state.SelectedCar.Value);
                var next = index < 0 ? 0 : (index + (key == Key.Right ? 1 : -1) + cars.Count) % cars.Count;
                actions.CarSelected(cars[next].Id);

                return true;
            }
            case Key.Enter:
                if (!state.Busy.Value && !state.BoardBusy.Value)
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
    {
        return Sx.View(
            name: () => "Time trial hub",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
            children:
            [
                StageSidebar(state, actions),
                Sx.View(
                    name: () => "Time trial board column",
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: SidebarWidth,
                        right: 0,
                        top: 0,
                        bottom: 0,
                        paddingTop: 20,
                        paddingBottom: 16,
                        paddingRight: 20,
                        flexDirection: FlexDirection.Column,
                        gapRow: 10
                    ),
                    children: [Board(state, actions)]
                )
            ]
        );
    }

    private const float SidebarWidth = 300;

    private static Node StageSidebar(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial stages",
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: 0,
                top: 0,
                bottom: 0,
                width: SidebarWidth,
                paddingTop: 20,
                paddingBottom: 16,
                paddingLeft: 16,
                paddingRight: 16,
                flexDirection: FlexDirection.Column,
                gapRow: 10,
                backgroundColor: Panel,
                borderRight: 1,
                borderColor: Border
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 2),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 30,
                                fontFamily: FontFamily.Adventure,
                                fontStyle: FontStyle.Bold,
                                foregroundColor: Theme.MenuBlue
                            ),
                            text: () => "TIME TRIALS"
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Dim),
                            text: () => "Race the fastest ghost of your car."
                        )
                    ]
                ),
                SourcePicker(state, actions),
                SearchBox(state, actions),
                Sx.View(
                    name: () => "Time trial stage list",
                    style: () => Sx.Styles(
                        flexGrow: 1,
                        minHeight: 0,
                        overflow: Overflow.Scroll,
                        flexDirection: FlexDirection.Column,
                        gapRow: 3,
                        paddingRight: 8
                    ),
                    onmount: view => view.MouseScrolled = e => view.TryScroll(e.Delta.Y, 0),
                    children:
                    [
                        Sx.For(
                            each: () => state.Stages.Value,
                            row: (stage, _) => StageRow(state, stage, actions)
                        ),
                        Sx.Show(
                            () => state.Stages.Value.Count == 0 && !state.Busy.Value,
                            () => Hint("No stages match.")
                        ),
                        Sx.Show(() => state.Busy.Value, () => Hint("Loading…"))
                    ]
                ),
                Status(state),
                Button.Create(
                    () => "← BACK",
                    actions.Back,
                    variant: ButtonVariant.Ghost,
                    size: ButtonSize.Sm,
                    fullWidth: true,
                    name: () => "Time trial back"
                )
            ]
        );

    private static Node SourcePicker(TimeTrialState state, Actions actions)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Row, flexShrink: 0, gapColumn: 8),
            children:
            [
                SourceButton(state, actions, false, "LOCAL", "Time trial source local"),
                SourceButton(state, actions, true, "ONLINE", "Time trial source online")
            ]
        );

    private static Node SourceButton(
        TimeTrialState state,
        Actions actions,
        bool online,
        string label,
        string name
    )
        => Button.Create(
            () => label,
            () => actions.SourceSelected(online),
            active: () => state.OnlineSource.Value == online,
            size: ButtonSize.Sm,
            style: () => Sx.Styles(flexGrow: 1),
            name: () => name
        );

    private static Node SearchBox(TimeTrialState state, Actions actions)
    {
        var input = Sx.TextInput(
            style: () => Sx.Styles(
                width: 100.Percent(),
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 10,
                paddingRight: 10,
                backgroundColor: Fill,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Border,
                borderRadius: 6,
                flexShrink: 0
            ),
            text: () => state.Search.Value,
            onchange: value =>
            {
                state.Search.Value = value;
                actions.SearchChanged(value);
            },
            placeholder: () => state.OnlineSource.Value ? "Search the archive…" : "Search stages…",
            onsubmit: _ =>
            {
                if (state.OnlineSource.Value)
                    actions.OnlineSearch(state.Search.Value);
            }
        );
        input.Name = "Time trial search";

        return input;
    }

    private static Node StageRow(TimeTrialState state, TimeTrialStageOption stage, Actions actions)
        => Sx.View(
            name: () => "Time trial stage " + stage.Id,
            style: () => Sx.Styles(
                flexShrink: 0,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 10,
                paddingRight: 10,
                flexDirection: FlexDirection.Column,
                gapRow: 2,
                backgroundColor: state.SelectedStage.Value == stage.Id ? Highlight : Fill,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: state.SelectedStage.Value == stage.Id ? TextBlue : Border,
                borderRadius: 6
            ),
            onmousedown: _ => actions.StageSelected(stage.Id),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 14,
                        fontFamily: FontFamily.NotoSans,
                        foregroundColor: state.SelectedStage.Value == stage.Id ? Color.White : TextBlue
                    ),
                    text: () => stage.Label
                ),
                Sx.Show(
                    () => !string.IsNullOrEmpty(stage.Subtitle),
                    () => Sx.Text(
                        style: () => Sx.TextStyles(fontSize: 10, foregroundColor: Dim),
                        text: () => stage.Subtitle ?? ""
                    )
                )
            ]
        );

    private static Node Board(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial leaderboard",
            style: () => Sx.Styles(
                flexGrow: 1,
                minHeight: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 8,
                paddingTop: 14,
                paddingBottom: 12,
                paddingLeft: 16,
                paddingRight: 16,
                backgroundColor: Panel,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Border,
                borderRadius: 10
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 2),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 24,
                                fontFamily: FontFamily.Adventure,
                                foregroundColor: Theme.MenuBlue
                            ),
                            text: () => state.StageName.Value
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Dim),
                            text: () => state.StageHint.Value
                        )
                    ]
                ),
                CarPicker(state, actions),
                Sx.View(
                    name: () => "Time trial board header",
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 8,
                        flexShrink: 0
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 16,
                                fontFamily: FontFamily.Adventure,
                                foregroundColor: TextBlue
                            ),
                            layout: () => Sx.Styles(flexGrow: 1, minWidth: 0),
                            text: () => state.CarName.Value
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: Dim),
                            text: () => $"{state.SelectedGhosts.Value}/{state.MaxGhosts.Value} ghosts"
                        )
                    ]
                ),
                GhostList(state, actions),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Row,
                        alignItems: Align.Center,
                        gapColumn: 8,
                        flexShrink: 0
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: Dim),
                            layout: () => Sx.Styles(flexGrow: 1, minWidth: 0),
                            text: () => "↑ ↓ stage · ← → car · Enter race · Esc back · click a ghost to include it"
                        ),
                        Button.Create(
                            () => state.Busy.Value ? "LOADING…" : "RACE",
                            actions.Play,
                            variant: ButtonVariant.Primary,
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(minWidth: 120),
                            name: () => "Time trial race"
                        )
                    ]
                ),
                Status(state)
            ]
        );

    private static Node CarPicker(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial cars",
            style: () => Sx.Styles(
                height: 58,
                flexShrink: 0,
                overflow: Overflow.Scroll,
                flexDirection: FlexDirection.Row,
                gapColumn: 6,
                paddingBottom: 4
            ),
            onmount: view => view.MouseScrolled = e => view.TryScroll(e.Delta.Y, 0),
            children:
            [
                Sx.For(
                    each: () => state.Cars.Value,
                    row: (car, _) => Button.Create(
                        () => car.Label,
                        () => actions.CarSelected(car.Id),
                        active: () => state.SelectedCar.Value == car.Id,
                        size: ButtonSize.Sm,
                        style: () => Sx.Styles(flexShrink: 0, maxWidth: 210),
                        name: () => "Time trial car " + car.Id
                    )
                )
            ]
        );

    private static Node GhostList(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial ghosts",
            style: () => Sx.Styles(
                flexGrow: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                flexDirection: FlexDirection.Column,
                gapRow: 4,
                paddingRight: 8
            ),
            onmount: view => view.MouseScrolled = e => view.TryScroll(e.Delta.Y, 0),
            children:
            [
                Sx.Show(
                    () => state.BoardBusy.Value,
                    () => Hint("Loading the board…")
                ),
                Sx.Show(
                    () => !state.BoardBusy.Value && !state.HasBoard.Value && state.BoardStatus.Value.Length > 0,
                    () => HintAccessor(() => state.BoardStatus.Value)
                ),
                Sx.Show(
                    () => state.HasBoard.Value && state.Ghosts.Value.Count == 0 && !state.BoardBusy.Value,
                    () => Hint("No uploaded times for this stage and car yet. Race your local best.")
                ),
                Sx.For(
                    each: () => state.Ghosts.Value,
                    row: (ghost, index) => GhostRow(ghost, index, actions)
                )
            ]
        );

    private static Node GhostRow(TimeTrialGhostRow ghost, int index, Actions actions)
        => Sx.View(
            name: () => "Time trial ghost " + ghost.Id,
            style: () => Sx.Styles(
                height: 42,
                flexShrink: 0,
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 10,
                paddingLeft: 10,
                paddingRight: 10,
                backgroundColor: ghost.Selected ? Highlight : Fill,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: ghost.Selected ? TextBlue : Border,
                borderRadius: 6
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 12, foregroundColor: Dim),
                    layout: () => Sx.Styles(width: 24, flexShrink: 0),
                    text: () => (index + 1).ToString()
                ),
                Sx.View(
                    style: () => Sx.Styles(flexGrow: 1, minWidth: 0, flexDirection: FlexDirection.Column),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 13,
                                fontFamily: FontFamily.NotoSans,
                                foregroundColor: ghost.Selected ? Color.White : TextBlue
                            ),
                            text: () => ghost.Username
                        ),
                        Sx.Text(
                            style: () => Sx.TextStyles(fontSize: 10, foregroundColor: Dim),
                            text: () => ghost.Local ? "YOUR LOCAL BEST" : ghost.Date
                        )
                    ]
                ),
                Sx.Text(
                    style: () => Sx.TextStyles(
                        fontSize: 14,
                        fontFamily: FontFamily.NotoSans,
                        fontStyle: FontStyle.Bold,
                        foregroundColor: TextBlue
                    ),
                    layout: () => Sx.Styles(flexShrink: 0),
                    text: () => ghost.Time
                ),
                Button.Create(
                    () => ghost.Selected ? "GHOST ON" : "GHOST",
                    () => actions.ToggleGhost(ghost.Id),
                    size: ButtonSize.Sm,
                    variant: ghost.Selected ? ButtonVariant.Primary : ButtonVariant.Ghost,
                    style: () => Sx.Styles(minWidth: 84, flexShrink: 0),
                    name: () => "Time trial toggle ghost " + ghost.Id
                ),
                Button.Create(
                    () => "WATCH",
                    () => actions.WatchGhost(ghost.Id),
                    size: ButtonSize.Sm,
                    variant: ButtonVariant.Ghost,
                    style: () => Sx.Styles(minWidth: 62, flexShrink: 0),
                    name: () => "Time trial watch ghost " + ghost.Id
                )
            ]
        );

    private static Node Status(TimeTrialState state)
        => Sx.Show(
            () => state.Status.Value.Length > 0,
            () => Sx.Text(
                style: () => Sx.WrappingText(fontSize: 11, foregroundColor: Theme.Warning),
                layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                text: () => state.Status.Value
            )
        );

    private static Node Hint(string text)
        => Sx.Text(
            style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Dim),
            layout: () => Sx.Styles(flexShrink: 0),
            text: () => text
        );

    private static Node HintAccessor(Func<string> text)
        => Sx.Text(
            style: () => Sx.WrappingText(fontSize: 11, foregroundColor: Dim),
            layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
            text: text
        );
}
