using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Plugins;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

/// <summary>What a free-play race needs beyond its stage: the gamemode and its declared rules.</summary>
public sealed record FreePlayRequest(
    string StageName,
    string Gamemode,
    IReadOnlyDictionary<string, string> Config,
    int BotCount
);

/// <summary>
/// The game rules shown after a free-play stage is picked. The gamemode schema comes from
/// <see cref="GamemodeCatalog"/>, so a plugin's options appear here without the menu knowing
/// what they mean.
/// </summary>
public sealed class FreePlaySetupState
{
    public Signal<bool> Visible { get; } = new(false);
    public Signal<string> StageName { get; } = new("");
    public Signal<string> StageLabel { get; } = new("");
    public Signal<string> Gamemode { get; } = new(DefaultGamemodes.PvP);
    public Signal<int> BotCount { get; } = new(Gameplay.FreePlayRoster.MaxOpponents);
    public Signal<IReadOnlyList<string>> Gamemodes { get; } =
        new([]);

    public Signal<IReadOnlyList<GamemodeConfigField>> Fields { get; } = new([]);
    public Signal<IReadOnlyDictionary<string, string>> Rules { get; } = new(new Dictionary<string, string>());

    /// <summary>Opens the rules for a stage, starting from the free-play PvP defaults.</summary>
    public void Open(string stageName, string stageLabel)
    {
        StageName.Value = stageName;
        StageLabel.Value = stageLabel;
        // Gamemodes that need other people are for the lobby.
        Gamemodes.Value = [.. MultiplayerContentPolicy.Gamemodes.Where(id => GamemodeCatalog.SingleplayerRefusal(id) is null)];
        Visible.Value = true;
        SelectGamemode(DefaultGamemodes.PvP);
    }

    public void Close() => Visible.Value = false;

    public void SelectGamemode(string gamemode)
    {
        if (!Gamemodes.Value.Contains(gamemode))
            Gamemodes.Value = [.. Gamemodes.Value, gamemode];
        Gamemode.Value = gamemode;
        BotCount.Value = gamemode == DefaultGamemodes.Rocket ? 0 : Gameplay.FreePlayRoster.MaxOpponents;
        var fields = GamemodeCatalog.ConfigFields(gamemode)
            .Where(field => field.Name != MultiplayerCarRestriction.RuleName && field.Name != LagPredictionRule.RuleName)
            .ToArray();
        Fields.Value = fields;

        var rules = GamemodeCatalog.DefaultRules(fields);
        // Free play has always started as a race where contact and fixing both matter.
        if (gamemode == DefaultGamemodes.PvP && rules.ContainsKey("constraint"))
            rules["constraint"] = "both";
        Rules.Value = rules;
    }

    public void SetRule(string name, string value)
    {
        var rules = new Dictionary<string, string>(Rules.Value) { [name] = value };
        Rules.Value = rules;
    }

    public IReadOnlyDictionary<string, string> BuildConfig() => new Dictionary<string, string>(Rules.Value);
}

/// <summary>Centred rules panel over the stage preview; the party starts when RACE is pressed.</summary>
public static class FreePlaySetupView
{
    public const string BackButtonName = "Free play setup back";
    public const string StartButtonName = "Free play setup start";
    public static Node Build(FreePlaySetupState state, Action start, Action back, Action browse)
        => Sx.Show(
            () => state.Visible.Value,
            () => Sx.View(
                name: () => "Free play setup",
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    top: 0,
                    left: 0,
                    right: 0,
                    bottom: 0,
                    alignItems: Align.Center,
                    justifyContent: Justify.Center,
                    paddingTop: 24,
                    paddingBottom: 24,
                    paddingLeft: 24,
                    paddingRight: 24,
                    backgroundColor: new Color(10, 18, 48, 130),
                    zIndex: 1000
                ),
                children:
                [
                    Sx.View(
                        name: () => "Free play rules panel",
                        style: () => Sx.Styles(
                            width: 560,
                            maxWidth: 94.Percent(),
                            maxHeight: 88.Percent(),
                            minHeight: 0,
                            flexDirection: FlexDirection.Column,
                            gapRow: 8,
                            paddingTop: 16,
                            paddingBottom: 16,
                            paddingLeft: 18,
                            paddingRight: 12,
                            backgroundColor: Theme.MenuPanel,
                            border: 3,
                            borderColor: Theme.MenuBorder,
                            cutTopRight: 16,
                            overflow: Overflow.Scroll
                        ),
                        children:
                        [
                            SignUi.Title(() => "FREE PLAY", 42),
                            Sx.Text(
                                style: () => Sx.TextStyles(
                                    fontSize: 14,
                                    fontStyle: FontStyle.Bold,
                                    foregroundColor: Theme.TextPrimary
                                ),
                                text: () => GamemodeAbout.ArenaName(state.Gamemode.Value) ?? state.StageLabel.Value
                            ),
                            Row(
                                "Gamemode",
                                Controls.Dropdown(
                                    () => [.. state.Gamemodes.Value.Select(GamemodeCatalog.DisplayName)],
                                    () => state.Gamemodes.Value.ToList().IndexOf(state.Gamemode.Value),
                                    index => state.SelectGamemode(state.Gamemodes.Value[index]),
                                    width: 320,
                                    name: "Free play gamemode"
                                )
                            ),
                            Row(
                                "",
                                Sx.View(
                                    style: () => Sx.Styles(flexDirection: FlexDirection.Row),
                                    children: MenuButton.Create(
                                        () => "MORE GAMEMODES",
                                        browse,
                                        size: ButtonSize.Sm,
                                        name: () => "Free play more gamemodes"
                                    )
                                )
                            ),
                            GamemodeAbout.Build(() => state.Gamemode.Value),
                            Row(
                                "Bots",
                                Controls.Dropdown(
                                    () => ["None (solo)", "1", "2", "3", "4", "5", "6"],
                                    () => state.BotCount.Value,
                                    index => state.BotCount.Value = index,
                                    width: 320,
                                    name: "Free play bots"
                                )
                            ),
                            Sx.For(
                                each: () => state.Fields.Value,
                                row: (field, _) => Sx.Show(
                                    () => field.IsVisible(name => state.Rules.Value.GetValueOrDefault(name)),
                                    () => Row(
                                        field.Label,
                                        field.IntegerInput && HasNumericChoices(field)
                                            ? IntegerRuleInput(state, field)
                                            : RuleDropdown(state, field)
                                    )
                                )
                            ),
                            Sx.Show(
                                () => state.Fields.Value.Count == 0,
                                () => Sx.Text(
                                    style: () => Sx.WrappingText(fontSize: 12, foregroundColor: Theme.MenuDim),
                                    text: () => "This gamemode has no editable rules."
                                )
                            ),
                            Sx.View(
                                style: () => Sx.Styles(
                                    flexDirection: FlexDirection.Row,
                                    justifyContent: Justify.FlexEnd,
                                    gapColumn: 8,
                                    flexShrink: 0,
                                    paddingTop: 6
                                ),
                                children:
                                [
                                    MenuButton.Create(
                                        () => "BACK",
                                        back,
                                        size: ButtonSize.Sm,
                                        name: () => BackButtonName
                                    ),
                                    MenuButton.Create(
                                        () => "RACE",
                                        start,
                                        variant: ButtonVariant.Primary,
                                        size: ButtonSize.Sm,
                                        name: () => StartButtonName
                                    )
                                ]
                            )
                        ]
                    )
                ]
            )
        );

    private static bool HasNumericChoices(GamemodeConfigField field)
        => field.Choices.Any(choice => int.TryParse(choice.Value, out _));

    private static Node IntegerRuleInput(FreePlaySetupState state, GamemodeConfigField field)
    {
        var values = field.Choices
            .Select(choice => int.TryParse(choice.Value, out var number) ? number : (int?)null)
            .Where(number => number.HasValue)
            .Select(number => number!.Value)
            .ToArray();
        var minimum = values.Min();
        var maximum = values.Max();
        var invalid = new Signal<bool>(false);
        var input = Sx.TextInput(style: () => Sx.Styles(
                width: 96,
                maxWidth: 100.Percent(),
                paddingTop: 6,
                paddingBottom: 6,
                paddingLeft: 10,
                paddingRight: 10,
                backgroundColor: SignPalette.Field,
                border: 2,
                borderColor: invalid.Value ? Theme.Danger : SignPalette.Board
            )
        );
        input.Name = "Free play rule " + field.Name;

        var current = state.Rules.Value.GetValueOrDefault(field.Name) ?? minimum.ToString();
        input.SetText(current);
        input.TextChanged = text => invalid.Value = text.Length > 0 && !IsAllowed(text);
        input.Submitted = Commit;
        input.Unfocused += () => Commit(input.Text ?? "");

        return input;

        bool IsAllowed(string text)
            => int.TryParse(text, out var value) && value >= minimum && value <= maximum;

        void Commit(string text)
        {
            if (!IsAllowed(text))
            {
                input.SetText(state.Rules.Value.GetValueOrDefault(field.Name) ?? current);
                invalid.Value = false;
            }
            else if (text != state.Rules.Value.GetValueOrDefault(field.Name))
                state.SetRule(field.Name, text);
        }
    }

    private static Node RuleDropdown(FreePlaySetupState state, GamemodeConfigField field)
    {
        var options = field.Choices.ToArray();

        return Controls.Dropdown(
            () => [.. options.Select(option => option.Label)],
            () => Array.FindIndex(options, option => option.Value == state.Rules.Value.GetValueOrDefault(field.Name)),
            index => state.SetRule(field.Name, options[index].Value),
            unselectedLabel: options.Length > 0 ? options[0].Label : "",
            width: 320,
            name: "Free play rule " + field.Name
        );
    }

    private static Node Row(string label, Node value)
        => Sx.View(
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Row,
                alignItems: Align.Center,
                gapColumn: 12,
                flexShrink: 0,
                paddingTop: 2,
                paddingBottom: 2
            ),
            children:
            [
                Sx.Text(
                    style: () => Sx.TextStyles(fontSize: 14, foregroundColor: Theme.MenuTextBlue),
                    layout: () => Sx.Styles(width: 180, flexShrink: 0),
                    text: () => label
                ),
                Sx.View(style: () => Sx.Styles(flexGrow: 1, minWidth: 0), children: value)
            ]
        );
}
