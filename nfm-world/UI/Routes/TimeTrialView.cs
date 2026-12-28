using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public sealed record TimeTrialGhostRow(
    int Id,
    string Username,
    int TotalTicks,
    bool Selected,
    bool Local = false,
    int Rank = 0
)
{
    public string Time => FormatTime(TotalTicks);

    public static string FormatTime(int ticks)
        => TimeSpan.FromSeconds(ticks / (double)Physics.TargetTps).ToString(@"m\:ss\.fff");
}

public sealed class TimeTrialState
{
    public StageSelectState Picker { get; } = new();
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
    public Signal<int> MaxGhosts { get; } = new(9);

    /// <summary>Fastest posted time, even when that row is the player's own upload and not a selectable ghost.</summary>
    public Signal<int?> WorldRecord { get; } = new(null);

    public bool CanRace => StageReady.Value && CarName.Value.Length > 0 && !Working.Value && !BoardBusy.Value;
}

public static class TimeTrialView
{
    public sealed record Actions(
        StageSelectView.Actions Picker,
        Action ChangeCar,
        Action<int> ToggleGhost,
        Action<int> WatchGhost,
        Action Play,
        Action Back
    );

    public static bool HandleKey(TimeTrialState state, Actions actions, Key key)
    {
        if (FocusManager.IsEditingText)
        {
            if (key != Key.Escape)
                return false;

            FocusManager.ClearFocus();

            return true;
        }

        if (StageSelectView.HandlePreviewNavigation(state.Picker, actions.Picker, key))
            return true;

        switch (key)
        {
            case Key.Tab:
                ShowStagePicker(state, !state.Picker.BrowserOpen.Value);

                return true;
            case Key.Enter when state.Picker.BrowserOpen.Value:
            case Key.Escape when state.Picker.BrowserOpen.Value:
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
                        Sx.Show(() => state.Picker.BrowserOpen.Value, () => StageBrowser(state, actions)),
                        RunCard(state, actions)
                    ]
                ),
                Leaderboard(state, actions)
            ]
        );

    private static void ShowStagePicker(TimeTrialState state, bool show)
    {
        FocusManager.ClearFocus();
        state.Picker.BrowserOpen.Value = show;
    }

    private static Styles Panel()
        => SignUi.PanelStyle.Over(Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6, padding: (10, 12)));

    private static Node StageBrowser(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial stages",
            style: () => Panel().Over(Sx.Styles(height: 282, flexShrink: 1, minHeight: 0)),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, justifyContent: Justify.SpaceBetween, flexShrink: 0),
                    children:
                    [
                        Title(() => "CHOOSE STAGE", 20),
                        Button.Create(
                            () => "Close",
                            () => ShowStagePicker(state, false),
                            variant: ButtonVariant.Ghost,
                            size: ButtonSize.Sm
                        )
                    ]
                ),
                StageSelectView.CompactPreviewBrowser(state.Picker, actions.Picker with
                {
                    StageSelected = stage =>
                    {
                        actions.Picker.StageSelected(stage);
                        ShowStagePicker(state, false);
                    }
                })
            ]
        );

    private static Node StageHeading(TimeTrialState state, Actions actions)
        => Sx.View(
            name: () => "Time trial stage preview",
            style: () => Panel().Over(
                Sx.Styles(
                    position: Position.Absolute,
                    left: 0,
                    top: 0,
                    width: 49.Percent(),
                    maxWidth: 430,
                    gapRow: 4
                )
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, justifyContent: Justify.SpaceBetween),
                    children:
                    [
                        SignUi.Title(() => "TIME TRIALS", 38),
                        Button.Create(
                            () => "BACK",
                            actions.Back,
                            variant: ButtonVariant.Ghost,
                            size: ButtonSize.Sm,
                            name: () => "Time trial back"
                        )
                    ]
                ),
                Title(() => state.StageName.Value.Length > 0 ? state.StageName.Value : "Choose a stage", 26),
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
                            () => ShowStagePicker(state, !state.Picker.BrowserOpen.Value),
                            active: () => state.Picker.BrowserOpen.Value,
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
                    style: () => Sx.Styles(minHeight: 42, opacity: state.CanRace ? 1f : 0.45f),
                    textStyle: () => Sx.TextStyles(fontSize: 22),
                    name: () => "Time trial race"
                ),
                Note(() => "↑↓ Category / Online  ·  ←→ Stage  ·  Tab Browse  ·  C Car")
            ]
        );

    private static Node TimeStat(string label, Func<string?> value)
        => Sx.View(
            style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 2, width: 0, flexGrow: 1, minWidth: 0),
            children:
            [
                Note(() => label),
                Sx.Text(
                    style: () => Signs.Label(20, outline: 1.5f),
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
                gapRow: 2
            )
        };
        list.AddChild(Sx.Show(() => state.BoardBusy.Value, () => Note(() => "Loading times…")));
        list.AddChild(
            Sx.Show(
                () => state.BoardStatus.Value.Length > 0,
                () => Note(
                    () => state.BoardStatus.Value,
                    Theme
                        .Warning
                )
            )
        );
        list.AddChild(
            Sx.Show(
                () => state.StageReady.Value
                      && state.CarName.Value.Length > 0
                      && !state.BoardBusy.Value
                      && state.BoardStatus.Value.Length == 0
                      && !state.Ghosts.Value.Any(row => !row.Local),
                () => Note(() => "No posted times yet.")
            )
        );
        list.AddChild(Sx.For(() => state.Ghosts.Value, (ghost, _) => GhostRow(ghost, actions)));

        return Sx.View(
            name: () => "Time trial leaderboard",
            style: () => Panel().Over(
                Sx.Styles(
                    position: Position.Absolute,
                    right: 0,
                    top: 0,
                    width: 43.Percent(),
                    maxWidth: 305,
                // Nine selectable ghosts plus "Your best" have to fit without scrolling.
                    maxHeight: 80.Percent(),
                    minHeight: 0,
                    gapRow: 4,
                    paddingTop: 8,
                    paddingBottom: 8
                )
            ),
            children:
            [
                SignUi.Header(() => "LEADERBOARD", bleed: (8, 12)),
                Sx.Show(
                    () => state.Ghosts.Value.Count > 0,
                    () => Sx.View(
                        style: () => Sx.Styles(gapColumn: 6, flexShrink: 0),
                        children:
                        [
                            TimeStat("Personal best", () => state.Ghosts.Value.FirstOrDefault(row => row.Local)?.Time),
                            TimeStat("World record", () => state.WorldRecord.Value is { } ticks
                                ? TimeTrialGhostRow.FormatTime(ticks)
                                : null)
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
                gapRow: 2,
                paddingTop: 3,
                paddingBottom: 3,
                paddingLeft: 6,
                paddingRight: 6,
                borderLeft: 3,
                borderColor: ghost.Selected ? SignPalette.Selected : Theme.Transparent,
                backgroundColor: ghost.Selected ? SignPalette.Board : SignPalette.Row
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 6),
                    children:
                    [
                        Sx.Show(
                            () => !ghost.Local,
                            () => Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 11, foregroundColor: Theme.MenuDim),
                                layout: () => Sx.Styles(width: 20, flexShrink: 0),
                                text: () => ghost.Rank.ToString()
                            )
                        ),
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
                            () => ghost.Selected ? "RACING" : "RACE",
                            () => actions.ToggleGhost(ghost.Id),
                            active: () => ghost.Selected,
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(padding: (1, 8)),
                            textStyle: () => Sx.TextStyles(fontSize: 13),
                            name: () => "Time trial toggle ghost " + ghost.Id
                        ),
                        Button.Create(
                            () => "WATCH",
                            () => actions.WatchGhost(ghost.Id),
                            variant: ButtonVariant.Ghost,
                            size: ButtonSize.Sm,
                            style: () => Sx.Styles(padding: (1, 8)),
                            textStyle: () => Sx.TextStyles(fontSize: 13),
                            name: () => "Time trial watch ghost " + ghost.Id
                        )
                    ]
                )
            ]
        );

    private static Node Title(Func<string> text, float size)
        => Sx.Text(
            style: () => Sx.WrappingText().Over(Signs.Label(size, outline: 1.5f)),
            layout: () => Sx.Styles(flexShrink: 0),
            text: text
        );

    private static Node Note(Func<string> text, Color? color = null)
        => Sx.Text(
            style: () => Sx.WrappingText(fontSize: 11, foregroundColor: color ?? Theme.MenuTextBlue),
            layout: () => Sx.Styles(flexShrink: 0),
            text: text
        );
}
