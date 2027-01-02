using NFMWorld.ClayDom.Events;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorld.UI.ViewModels;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

/// <summary>
/// The main menu. Port of <c>data/uis/routes/mainmenu.luau</c>.
/// </summary>
/// <remarks>
/// Pages are a stack of plain records; pushing or popping replaces the stack signal,
/// which re-renders the title and the keyed item list. Items are keyed by object
/// identity, so a page change rebuilds only what differs.
/// </remarks>
public static class MainMenuView
{
    private const int RowsTop = 262;
    private const int MenuRows = 6;

    public sealed class MenuItem(string label, string description, Action action, bool enabled = true)
    {
        public string Label { get; } = label;
        public string Description { get; } = description;
        public bool Enabled { get; } = enabled;
        public Action Action { get; } = enabled ? action : () => { };
    }

    public sealed record MenuPage(string Title, IReadOnlyList<MenuItem> Items);

    /// <summary>What the menu asks the game to do. The phase fills these in.</summary>
    public sealed record Actions(
        Action Play,
        Action Garage,
        Action ModelEditor,
        Action StageEditor,
        Action TimeTrials,
        Action<string> Unavailable,
        Action Replays,
        Action Account,
        Action Multiplayer,
        Action MyContent,
        Action<string> Campaign,
        Action Community,
        Action CampaignEditor,
        Action Achievements,
        Action? CheckForUpdates = null,
        Action? DownloadGame = null
    );

    private static readonly Signal<IReadOnlyList<MenuPage>> PageStack = new([]);
    private static readonly Signal<bool> SettingsOpen = new(false);
    private static readonly Signal<bool> QuitOpen = new(false);
    public static bool HasBlockingOverlay => SettingsOpen.Value || QuitOpen.Value;
    private static readonly Signal<int> QuitChoice = new(0);
    private static readonly Signal<string> Description = new("Choose your next drive.");
    private static readonly Signal<int> SelectedIndex = new(0);
    private static Func<MenuPage>? _currentPage;

    /// <summary>The page tree, with the current page's items. <paramref name="actions"/> supplies the game callbacks.</summary>
    public static MenuPage MainPage(Actions actions) => new(
        "NFM WORLD",
        [
            new("PLAY", "Play public, private matches online or play singleplayer.", () => PushPage(BuildPlayMenu(actions))),
            new("GARAGE", "Customize and inspect your vehicles in the garage.", actions.Garage),
            new("WORKSHOP", "Build your own models and stages.", () => PushPage(BuildWorkshopMenu(actions))),
            new("SETTINGS", "Adjust game settings.", () => SettingsOpen.Value = true),
            new("EXTRAS", "View credits, statistics, achievements and replays.", () => PushPage(BuildExtrasMenu(actions))),
            new(
                "QUIT",
                "Exit the game.",
                () =>
                {
                    QuitChoice.Value = 0;
                    QuitOpen.Value = true;
                }
            ),
        ]
    );

    public static Node Build(Actions actions, Node logo, string exeVersion = "")
    {
        // Built once, not per read: the items hold lambdas that capture `actions`, so a
        // freshly built page never compares equal to the mounted one. `For` keys by value,
        // so those items would be torn down and re-appended on every read - which is what
        // reordered the menu (the stable-delegate items kept their slots) and gave the
        // recreated rows fresh hover signals.
        var root = MainPage(actions);
        Description.Value = root.Items[0].Description;

        MenuPage CurrentPage()
        {
            var stack = PageStack.Value;

            return stack.Count > 0 ? stack[^1] : root;
        }

        _currentPage = CurrentPage;

        var panel = Sx.View(
            style: () => Sx.Styles(
                visibility: SettingsOpen.Value ? Visibility.Hidden : Visibility.Visible,
                position: Position.Absolute,
                left: 0,
                top: RowsTop,
                flexDirection: FlexDirection.Column,
                alignItems: Align.FlexStart
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(
                        position: Position.Absolute,
                        left: 40,
                        top: 14 - RowsTop,
                        // Leaves room for the page title between it and the rows.
                        width: PageStack.Value.Count > 0 ? 290 : 345,
                        pointerEvents: false
                    ),
                    children: [logo]
                ),
                Sx.Show(
                    () => PageStack.Value.Count > 0,
                    () => SignUi.Title(
                        () => CurrentPage().Title,
                        38,
                        () => Sx.Styles(position: Position.Absolute, bottom: 100.Percent(), left: SignUi.Inset - 4)
                    )
                ),
                Sx.View(
                    style: () => Sx.Styles(
                        flexDirection: FlexDirection.Column,
                        height: MenuRows * (SignUi.RowHeight + SignUi.RowGap),
                        flexShrink: 0,
                        gapRow: SignUi.RowGap,
                        alignItems: Align.FlexStart
                    ),
                    children: Sx.For(
                        each: () => CurrentPage().Items,
                        row: (item, index) => ItemButton(item, index)
                    )
                ),
                Sx.Text(
                    style: () => SignUi.Caption(),
                    layout: () => Sx.Styles(marginTop: 8, marginLeft: SignUi.Inset),
                    text: () => Description.Value
                ),
                Sx.Text(
                    style: () => SignUi.Caption(13).Over(Sx.TextStyles(foregroundColor: SignPalette.Pale)),
                    layout: () => Sx.Styles(marginTop: 10, marginLeft: SignUi.Inset),
                    text: () => UiState.MainMenu.StageName.Value
                )
            ]
        );

        return Sx.View(
            style: () => Sx.Styles(
                position: Position.Absolute,
                left: 0,
                top: 0,
                width: 100.Percent(),
                height: 100.Percent(),
                pointerEvents: !SettingsOpen.Value && !QuitOpen.Value
            ),
            children:
            [
                panel,
                AccountChip(actions),
                Sx.Show(
                    () => OperatingSystem.IsBrowser() && actions.DownloadGame is not null,
                    () => DownloadChip(actions.DownloadGame!)
                ),
                Sx.Text(
                    style: () => SignUi.Caption(11),
                    layout: () => Sx.Styles(
                        position: Position.Absolute,
                        left: SignUi.Inset,
                        bottom: 12,
                        pointerEvents: false
                    ),
                    text: () => exeVersion
                )
            ]
        );
    }

    /// <summary>The signed-in name (or SIGN IN) in the corner, outside the page list.</summary>
    private static Node AccountChip(Actions actions)
        => CornerBoard(
            () => UiState.MainMenu.IsLoggedIn.Value ? UiState.MainMenu.PlayerName.Value : "SIGN IN",
            actions.Account,
            "Main menu account",
            () => Sx.Styles(top: 20)
        );

    /// <summary>Web only: the browser build has no installer, so offer the desktop download instead.</summary>
    private static Node DownloadChip(Action download)
        => CornerBoard(() => "DOWNLOAD GAME", download, "Main menu download game", () => Sx.Styles(bottom: 20));

    /// <summary>A board standing out from the right edge of the screen.</summary>
    private static Node CornerBoard(Func<string> label, Action onPress, string name, Func<Styles> place) => Sx.Pressable(
        onPress,
        state => UiThemes.Board(
            state.Hot ? SignPalette.SelectedTop : SignPalette.BoardTop,
            state.Hot ? SignPalette.Selected : SignPalette.Board
        ).Unset(Styles.Property.CutTopRight).Over(
            Sx.Styles(
                position: Position.Absolute,
                right: -4,
                height: 42,
                alignItems: Align.Center,
                padding: (0, 32, 0, 30),
                cutTopLeft: 10,
                visibility: SettingsOpen.Value ? Visibility.Hidden : Visibility.Visible
            )
        ).Over(place()),
        state =>
        {
            var text = Sx.Text(style: () => UiThemes.Lettering(20, state.Hot), text: label);
            text.Name = name + " label";

            return text;
        },
        () => name,
        focusable: false
    );

    private static View ItemButton(MenuItem item, int index) => SignUi.Row(
        () => item.Label,
        () => SelectedIndex.Value == index,
        item.Action,
        () =>
        {
            if (!item.Enabled)
                return;
            SelectedIndex.Value = index;
            Description.Value = item.Description;
        },
        (item.Enabled ? "Main menu item " : "Main menu unavailable ") + item.Label,
        !item.Enabled,
        !item.Enabled ? Sx.Text(style: () => Signs.Label(17, Theme.Warning, 1.5f), text: () => "SOON")
            : item.Label == "GARAGE" ? GarageView.NewItemBadge() : null
    );

    private static MenuPage BuildPlayMenu(Actions actions) => new(
        "PLAY",
        [
            new("SINGLEPLAYER", "Play the original single player experiences.", () => PushPage(BuildSpMenu(actions))),
            // One lobby: whether a race is rated is chosen per-race, not here.
            new("MULTIPLAYER", "Play online with other players.", actions.Multiplayer),
            new("TRAINING", "Train your skills and learn the game mechanics.", () => PushPage(BuildTrainingMenu(actions))),
            new("BACK", "Return to the previous menu.", PopPage),
        ]
    );

    private static MenuPage BuildSpMenu(Actions actions) => new(
        "SINGLEPLAYER",
        [
            new("NFM1", "Play the original NFM1 singleplayer campaign.", () => actions.Campaign("nfm1")),
            new("NFM2", "Play the original NFM2 singleplayer campaign.", () => actions.Campaign("nfm2")),
            new("COMMUNITY", "Play custom experiences crafted by the community.", actions.Community),
            new("FREE PLAY", "Play a customizable casual game.", actions.Play),
            new("BACK", "Return to the previous menu.", PopPage),
        ]
    );

    private static MenuPage BuildWorkshopMenu(Actions actions) => new(
        "WORKSHOP",
        [
            new("MODEL EDITOR", "View and edit custom models.", actions.ModelEditor),
            new("STAGE EDITOR", "Design your own stages.", actions.StageEditor),
            new("ARCHIVE", "Browse user generated content.", () => ArchiveBrowser.Open()),
            new("MY CONTENT", "Manage your published content.", actions.MyContent),
            new("CAMPAIGN EDITOR", "Craft custom experiences.", actions.CampaignEditor),
            new("BACK", "Return to the previous menu.", PopPage),
        ]
    );

    private static MenuPage BuildExtrasMenu(Actions actions) => new(
        "EXTRAS",
        [
            new("CREDITS", "View game credits.", () => actions.Unavailable("credits"), enabled: false),
            new("STATS", "View your gameplay statistics.", () => actions.Unavailable("stats"), enabled: false),
            new("ACHIEVEMENTS", "Goals to reach, and the items they give.", actions.Achievements),
            new("REPLAYS", "Browse and watch saved replays.", actions.Replays),
            .. (actions.CheckForUpdates is { } check
                ? new[] { new MenuItem("CHECK FOR UPDATES", "Look for a new stable release.", check) }
                : Array.Empty<MenuItem>()),
            new("BACK", "Return to the previous menu.", PopPage),
        ]
    );

    private static MenuPage BuildTrainingMenu(Actions actions) => new(
        "TRAINING",
        [
            new("TIME TRIALS", "Flex your fastest time against other people.", actions.TimeTrials),
            new(
                "CHALLENGES",
                "Complete challenges to sharpen your mechanical skills.",
                () => actions.Unavailable("challenges"),
                enabled: false
            ),
            new("TUTORIAL", "Learn the rules and controls of the game.", () => actions.Unavailable("tutorial"), enabled: false),
            new("BACK", "Return to the previous menu.", PopPage),
        ]
    );

    private static void PushPage(MenuPage page)
    {
        PageStack.Value = [.. PageStack.Value, page];
        SelectFirst();
    }

    private static void PopPage()
    {
        PageStack.Value = PageStack.Value.Count > 0
            ? [.. PageStack.Value.Take(PageStack.Value.Count - 1)]
            : PageStack.Value;
        SelectFirst();
    }

    private static void SelectFirst()
    {
        var items = _currentPage?.Invoke().Items;
        var index = items?.ToList().FindIndex(item => item.Enabled) ?? -1;
        SelectedIndex.Value = Math.Max(0, index);
        Description.Value = items is { Count: > 0 }
            ? items[SelectedIndex.Value].Description : "Choose your next drive.";
    }

    public static void KeyPressed(Key key)
    {
        if (QuitOpen.Value)
        {
            if (key is Key.Left or Key.Right or Key.Up or Key.Down)
                QuitChoice.Value = 1 - QuitChoice.Value;
            else if (key == Key.Enter)
            {
                if (QuitChoice.Value == 1)
                    GameSparker.Game.Window.RequestClose();
                else
                    QuitOpen.Value = false;
            }

            return;
        }

        if (SettingsOpen.Value || _currentPage is null)
            return;
        var items = _currentPage().Items;

        if (key is Key.Up or Key.Down)
        {
            for (var step = 0; step < items.Count; step++)
            {
                SelectedIndex.Value = (SelectedIndex.Value + (key == Key.Up ? -1 : 1) + items.Count) % items.Count;

                if (items[SelectedIndex.Value].Enabled)
                    break;
            }

            Description.Value = items[SelectedIndex.Value].Description;
        }
        else if (key == Key.Enter)
            items[Math.Clamp(SelectedIndex.Value, 0, items.Count - 1)].Action();
        else if (key == Key.Escape)
            NavigateBack();
    }

    public static bool NavigateBack()
    {
        if (QuitOpen.Value)
        {
            QuitOpen.Value = false;

            return true;
        }

        if (SettingsOpen.Value)
        {
            SettingsOpen.Value = false;

            return true;
        }

        if (PageStack.Value.Count == 0)
            return false;
        PopPage();

        return true;
    }

    /// <summary>Clears the page stack, for when the menu is re-entered.</summary>
    public static void Reset()
    {
        PageStack.Value = [];
        SettingsOpen.Value = false;
        QuitOpen.Value = false;
        SelectFirst();
    }

    public static Node SettingsOverlay() => Sx.Show(
        when: () => SettingsOpen.Value,
        then: () => SettingsView.Build(() => SettingsOpen.Value = false, menuPreviewAvailable: true)
    );

    public static Node QuitOverlay() => Sx.Show(
        () => QuitOpen.Value,
        () => MessageDialog.Build(
            "QUIT NFM WORLD?",
            "Are you sure you want to quit the game?",
            [
                new("CANCEL", () => QuitOpen.Value = false),
                new("QUIT", () => GameSparker.Game.Window.RequestClose())
            ],
            QuitChoice
        )
    );
}
