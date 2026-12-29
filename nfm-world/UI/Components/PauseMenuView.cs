using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Hud;
using NFMWorld.UI.Routes;
using NFMWorld.UI.ViewModels;
using NFMWorldLibrary.Hud;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

public static class PauseMenuView
{
    private const float RowsTop = 230;
    private static readonly Signal<Page> CurrentPage = new(Page.Menu);

    private static readonly Signal<bool> HudPreview = new(false);

    /// <summary>The menu takes the HUD's place, except while the settings preview it.</summary>
    public static bool CoversHud => CurrentPage.Value != Page.Settings || !HudPreview.Value;

    private enum Page
    {
        Menu,
        Settings,
        ConfirmQuit,
        ConfirmRestart
    }

    private sealed class InputView(Func<Key, bool> handleKey) : View
    {
        public bool HandleKey(Key key) => handleKey(key);
    }

    public static bool HandleKeyPressed(Node? node, Key key)
    {
        if (node is null || node is Component { IsDisplayed: false })
            return false;
        if (node is InputView menu)
            return menu.HandleKey(key);

        foreach (var child in node.VisualChildren)

            if (HandleKeyPressed(child, key))
                return true;
        return false;
    }

    public static Node Build(RaceHudView.Actions actions)
    {
        var page = CurrentPage;
        page.Value = Page.Menu;
        var selected = new Signal<int>(0);
        var race = UiState.Race;

        // RESTART only exists when this client owns the race. Online the Game Master does, and
        // resetting the local gamemode would just desync it.
        var items = new List<(string Label, string Description, Action Activate)
                    >
        {
            ("RESUME", "Get back to the action.", actions.Resume)
        };
        if (actions.Restart is not null)
            items.Add(("RESTART", "Start a fresh run on this stage.", () => Open(Page.ConfirmRestart)));
        items.Add(("SETTINGS", "Adjust controls, display, audio and gameplay.", () => Open(Page.Settings)));
        items.Add(("LEAVE GAME", "Leave this game and return to the main menu.", () => Open(Page.ConfirmQuit)));

        void Open(Page next)
        {
            selected.Value = 0;
            page.Value = next;
        }

        void Activate()
        {
            if (page.Value == Page.Menu)
                items[selected.Value].Activate();
            else if (selected.Value == 0)
                Open(Page.Menu);
            else if (page.Value == Page.ConfirmRestart)
                actions.Restart?.Invoke();
            else if (page.Value == Page.ConfirmQuit)
                actions.Quit();
        }

        bool HandleKey(Key key)
        {
            if (page.Value == Page.Settings)
                return true;
            var count = page.Value == Page.Menu ? items.Count : 2;

            if (key is Key.Up or Key.Down or Key.Left or Key.Right)
            {
                var direction = key is Key.Up or Key.Left ? -1 : 1;
                selected.Value = (selected.Value + direction + count) % count;
            }
            else if (key is Key.Enter or Key.Space)
                Activate();
            else if (key == Key.Escape)
            {
                if (page.Value == Page.Menu)
                    actions.Resume();
                else
                    Open(Page.Menu);
            }
            return true;
        }

        Node Menu() => Overlay(
            "PAUSED",
            [.. items.Select((item, index) => MenuRow(item.Label, index, selected, Activate))],
            () => items[Math.Clamp(selected.Value, 0, items.Count - 1)].Description,
            RaceInfo(race)
        );

        Node Confirmation(bool restart) => Overlay(
            restart ? "RESTART RUN?" : "LEAVE GAME?",
            [
                MenuRow("CANCEL", 0, selected, Activate),
                MenuRow(restart ? "RESTART" : "LEAVE GAME", 1, selected, Activate)
            ],
            () => restart ? "Your current run will be reset." : "Your current game progress will be lost."
        );

        var root = new InputView(HandleKey)
        {
            Styles = Sx.Styles(
                position: Position.Absolute,
                top: 0,
                bottom: 0,
                left: 0,
                right: 0,
                zIndex: 10
            )
        };
        root.AddChild(
            Sx.Switch(
                page,
                new Dictionary<Page, Func<Node>>
                {
                    [Page.Menu] = Menu,
                    [Page.Settings] = () => SettingsView.Build(() => Open(Page.Menu), hudPreview: HudPreview),
                    [Page.ConfirmQuit] = () => Confirmation(false),
                    [Page.ConfirmRestart] = () => Confirmation(true)
                }
            )
        );
        return root;
    }

    private static View Overlay(string title, Node[] rows, Func<string> description, Node? side = null) => Sx.View(
        style: () => Sx.Styles(
            position: Position.Absolute,
            inset: 0,
            backgroundColor: new Color(10, 18, 48, 130)
        ),
        children:
        [
            SignUi.Title(
                () => title,
                78,
                () => Sx.Styles(position: Position.Absolute, left: SignUi.Inset - 4, top: RowsTop - 108)
            ),
            Sx.View(
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    left: 0,
                    top: RowsTop,
                    flexDirection: FlexDirection.Column,
                    alignItems: Align.FlexStart,
                    gapRow: SignUi.RowGap
                ),
                children:
                [
                    .. rows,
                    Sx.Text(
                        style: () => SignUi.Caption(),
                        layout: () => Sx.Styles(marginTop: 10, marginLeft: SignUi.Inset),
                        text: description
                    )
                ]
            ),
            side
        ]
    );

    private static View RaceInfo(UiState.RaceState race) => SignUi.Panel(
        () => "THIS RACE",
        () => Sx.Styles(position: Position.Absolute, right: -4, top: 148, width: 326, paddingBottom: 12),
        children:
        [
            Sx.Show(() => race.TotalLaps.Value > 0, () => InfoItem("Lap", () => $"{race.Lap.Value} / {race.TotalLaps.Value}")),
            Sx.Show(
                () => ((IHudData)race).HasPosition,
                () => InfoItem("Position", () => $"{race.Position.Value} / {race.TotalRacers.Value}")
            ),
            Sx.Show(() => race.TimeTrial, () => InfoItem("Lap time", () => HudText.FormatTime(race.LapTimeMs.Value))),
            Sx.Show(
                () => race.Racers.Count > 1,
                () => InfoItem(
                    "Wasted",
                    () =>
                    {
                        _ = race.PresentationRevision.Value;

                        return $"{race.Racers.Count(racer => racer.Wasted)} of {race.Racers.Count}";
                    }
                )
            )
        ]
    );

    private static View InfoItem(string label, Func<string> value) => Sx.View(
        style: () => Sx.Styles(
            alignItems: Align.Center,
            justifyContent: Justify.SpaceBetween,
            height: 37,
            padding: (0, 20)
        ),
        children:
        [
            Sx.Text(style: () => Sx.TextStyles(fontSize: 15, foregroundColor: SignPalette.Pale), text: () => label),
            Sx.Text(style: () => Signs.Label(21, outline: 1.5f), text: value)
        ]
    );

    private static View MenuRow(string label, int index, Signal<int> selected, Action activate) => SignUi.Row(
        () => label,
        () => selected.Value == index,
        () =>
        {
            selected.Value = index;
            activate();
        },
        () => selected.Value = index,
        "Pause menu item " + label
    );
}
