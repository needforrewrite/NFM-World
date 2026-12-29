using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public sealed record CampaignStageRow(string Id, int Number, string Name, bool Unlocked, bool Won);

public enum CampaignAction
{
    Play,
    Practice,
    ChangeCar,
    NewRun,
    Back
}

public sealed class CampaignState
{
    public Signal<string> Title { get; } = new("");
    public Signal<IReadOnlyList<CampaignStageRow>> Stages { get; } = new([]);
    public Signal<string> Selected { get; } = new("");
    public Signal<CampaignAction> Highlighted { get; } = new(CampaignAction.Play);
    public Signal<int> Opponents { get; } = new(0);
    public Signal<string> CarName { get; } = new("");
    public Signal<string> Unlocks { get; } = new("");
    public Signal<bool> Working { get; } = new(false);
    public Signal<string> Status { get; } = new("");
}

public static class CampaignView
{
    public sealed record Actions(Action<string> SelectStage, Action<CampaignAction> Run);

    public static Node Build(CampaignState state, Actions actions)
    {
        var list = new StageList(state)
        {
            Name = "Campaign stage list",
            Styles = Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexGrow: 1,
                minHeight: 0,
                overflow: Overflow.Scroll,
                paddingRight: 8,
                gapRow: 2
            )
        };
        list.AddChild(Sx.For(() => state.Stages.Value, (row, _) => StageRow(state, actions, row)));

        return Sx.View(
            name: () => "Campaign",
            style: () => Sx.Styles(width: 100.Percent(), height: 100.Percent()),
            children:
            [
                Sx.View(
                    style: () => Panel().Over(
                        Sx.Styles(
                            position: Position.Absolute,
                            left: 0,
                            top: 0,
                            bottom: 0,
                            width: 36.Percent(),
                            maxWidth: 320,
                            minHeight: 0
                        )
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.WrappingText().Over(Signs.Title(38)),
                            layout: () => Sx.Styles(flexShrink: 0),
                            text: () => state.Title.Value
                        ),
                        list
                    ]
                ),
                Sx.View(
                    name: () => "Campaign stage details",
                    style: () => Panel().Over(
                        Sx.Styles(
                            position: Position.Absolute,
                            right: 0,
                            bottom: 0,
                            width: 44.Percent(),
                            maxWidth: 380
                        )
                    ),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.WrappingText().Over(Signs.Label(26, outline: 2)),
                            text: () => Current(state)?.Name ?? ""
                        ),
                        Label(() => $"{state.Opponents.Value} opponents  ·  {state.CarName.Value}", 12, Theme.MenuTextBlue),
                        Sx.Show(
                            () => state.Unlocks.Value.Length > 0,
                            () => Label(() => "Unlocks: " + state.Unlocks.Value, 12, Theme.MenuTextBlue)
                        ),
                        Sx.Show(
                            () => state.Status.Value.Length > 0,
                            () => Label(() => state.Status.Value, 12, Theme.Warning)
                        ),
                        Sx.View(
                            style: () => Sx.Styles(gapColumn: 6, gapRow: 6, flexWrap: Wrap.Wrap),
                            children:
                            [
                                ActionButton(state, actions, CampaignAction.Play, "PLAY"),
                                ActionButton(state, actions, CampaignAction.Practice, "PRACTICE"),
                                ActionButton(state, actions, CampaignAction.ChangeCar, "CHANGE CAR"),
                                ActionButton(state, actions, CampaignAction.NewRun, "NEW RUN"),
                                ActionButton(state, actions, CampaignAction.Back, "BACK")
                            ]
                        )
                    ]
                )
            ]
        );
    }

    /// <summary>Keeps the keyboard selection visible.</summary>
    private sealed class StageList(CampaignState state) : ScrollView
    {
        private Component? _last;

        protected override bool OnPostLayout()
        {
            var name = "Campaign stage " + Current(state)?.Number;
            var target = Find(this, name);

            if (target is not null && !ReferenceEquals(target, _last))
                target.ScrollIntoView();
            _last = target;

            return base.OnPostLayout();
        }

        private static Component? Find(Node root, string name)
        {
            if (root is Component component && component.Name == name)
                return component;

            foreach (var child in root.VisualChildren)
            {
                if (Find(child, name) is { } found)
                    return found;
            }

            return null;
        }
    }

    private static CampaignStageRow? Current(CampaignState state)
        => state.Stages.Value.FirstOrDefault(row => row.Id == state.Selected.Value);

    private static Styles Panel()
        => SignUi.PanelStyle.Over(Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6, padding: (10, 12)));

    private static Node Label(Func<string?> text, int size, Color color)
        => Sx.Text(style: () => Sx.WrappingText(fontSize: size, foregroundColor: color), text: text);

    private static Node StageRow(CampaignState state, Actions actions, CampaignStageRow row)
    {
        return MenuButton.Create(
            () => $"{row.Number}. {(row.Unlocked ? row.Name : "Locked")}{(row.Won ? "  -  WON" : "")}",
            () =>
            {
                if (row.Unlocked)
                    actions.SelectStage(row.Id);
            },
            active: () => state.Selected.Value == row.Id,
            size: ButtonSize.Sm,
            name: () => "Campaign stage " + row.Number,
            style: () => Sx.Styles(
                flexShrink: 0,
                minHeight: 34,
                justifyContent: Justify.FlexStart,
                opacity: row.Unlocked ? 1f : 0.45f
            ),
            keyboardNavigation: false
        );
    }

    private static Node ActionButton(CampaignState state, Actions actions, CampaignAction action, string label)
        => MenuButton.Create(
            () => label,
            () =>
            {
                state.Highlighted.Value = action;
                actions.Run(action);
            },
            active: () => state.Highlighted.Value == action,
            size: ButtonSize.Sm,
            name: () => "Campaign " + label,
            style: () => Sx.Styles(minHeight: 28, flexGrow: 1),
            keyboardNavigation: false
        );
}
