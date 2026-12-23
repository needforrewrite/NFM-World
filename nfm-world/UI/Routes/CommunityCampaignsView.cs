using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public enum CommunityTab
{
    Local,
    Saved,
    Online
}

public sealed record CommunityCampaignRow(string Id, string Name, string Detail);

public sealed class CommunityState
{
    public Signal<CommunityTab> Tab { get; } = new(CommunityTab.Local);
    public Signal<IReadOnlyList<CommunityCampaignRow>> Rows { get; } = new([]);
    public Signal<int> Cursor { get; } = new(0);
    public Signal<string> Query { get; } = new("");
    public Signal<string> Status { get; } = new("");
    public Signal<bool> Busy { get; } = new(false);
    public Signal<bool> HasMore { get; } = new(false);
}

public static class CommunityCampaignsView
{
    public sealed record Actions(
        Action Back,
        Action<CommunityTab> SelectTab,
        Action Search,
        Action LoadMore,
        Action<CommunityCampaignRow> Play
    );

    public static Node Build(CommunityState state, Actions actions) => Sx.View(
        name: () => "Community",
        style: () => Sx.Styles(
            width: 100.Percent(),
            height: 100.Percent(),
            paddingTop: 20,
            paddingBottom: 20,
            alignItems: Align.Center,
            justifyContent: Justify.Center,
            backgroundColor: new Color(3, 8, 20)
        ),
        children: Sx.View(
            style: () => Sx.Styles(
                width: 860,
                maxWidth: 96.Percent(),
                height: 620,
                maxHeight: 100.Percent(),
                minHeight: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 10,
                paddingTop: 20,
                paddingBottom: 20,
                paddingLeft: 20,
                paddingRight: 20,
                borderRadius: 10,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: Theme.MenuBorder,
                backgroundColor: Theme.MenuPanel
            ),
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, justifyContent: Justify.SpaceBetween, flexShrink: 0),
                    children:
                    [
                        Sx.Text(
                            style: () => Sx.TextStyles(
                                fontSize: 32,
                                fontStyle: FontStyle.Bold,
                                fontFamily: FontFamily.Adventure,
                                foregroundColor: Theme.MenuBlue
                            ),
                            text: () => "COMMUNITY CAMPAIGNS"
                        ),
                        MenuButton.Create(() => "BACK", actions.Back, size: ButtonSize.Sm, name: () => "Community back")
                    ]
                ),
                Sx.View(
                    style: () => Sx.Styles(flexShrink: 0),
                    children:
                    [
                        Tab(state, actions, CommunityTab.Local, "LOCAL"),
                        Tab(state, actions, CommunityTab.Saved, "SAVED"),
                        Tab(state, actions, CommunityTab.Online, "ONLINE")
                    ]
                ),
                Sx.Show(
                    () => state.Tab.Value == CommunityTab.Online,
                    () => Sx.TextInput(
                        style: () => Sx.Styles(
                            flexShrink: 0,
                            height: 32,
                            paddingTop: 7,
                            paddingBottom: 7,
                            paddingLeft: 12,
                            paddingRight: 12,
                            backgroundColor: Theme.MenuFill,
                            borderRadius: 4
                        ),
                        text: () => state.Query.Value,
                        onchange: text => state.Query.Value = text,
                        placeholder: () => "Name, #tag or @creator, then Enter",
                        onsubmit: _ => actions.Search(),
                        textStyle: () => Sx.TextStyles(fontSize: 13)
                    )
                ),
                Sx.Show(
                    () => state.Status.Value.Length > 0,
                    () => Sx.Text(
                        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
                        style: () => Sx.WrappingText(fontSize: 12, foregroundColor: Theme.Warning),
                        text: () => state.Status.Value
                    )
                ),
                Sx.View(
                    name: () => "Community list",
                    style: () => Sx.Styles(
                        flexGrow: 1,
                        minHeight: 0,
                        flexDirection: FlexDirection.Column,
                        overflow: Overflow.Scroll,
                        paddingRight: 8
                    ),
                    children: Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexDirection: FlexDirection.Column,
                            gapRow: 8
                        ),
                        children:
                        [
                            Sx.For(() => state.Rows.Value, (row, _) => Row(state, actions, row)),
                            Sx.Show(
                                () => state.Rows.Value.Count == 0,
                                () => Sx.Text(
                                    style: () => Sx.TextStyles(fontSize: 13, foregroundColor: Theme.TextFaint),
                                    text: () => state.Busy.Value ? "Loading..." : "No campaigns here yet."
                                )
                            ),
                            Sx.Show(
                                () => state.HasMore.Value,
                                () => MenuButton.Create(() => "MORE", actions.LoadMore, size: ButtonSize.Sm)
                            )
                        ]
                    )
                )
            ]
        )
    );

    private static Node Tab(CommunityState state, Actions actions, CommunityTab tab, string label)
        => MenuTab.Create(
            () => label,
            () => state.Tab.Value == tab,
            () => actions.SelectTab(tab),
            name: () => "Community tab " + label
        );

    private static Node Row(CommunityState state, Actions actions, CommunityCampaignRow row)
    {
        bool Selected() => state.Cursor.Value < state.Rows.Value.Count && state.Rows.Value[state.Cursor.Value].Id == row.Id;

        return Sx.View(
            name: () => "Community row " + row.Name,
            style: () => Sx.Styles(
                flexShrink: 0,
                alignItems: Align.Center,
                gapColumn: 12,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 12,
                paddingRight: 12,
                borderRadius: 6,
                backgroundColor: Selected() ? Theme.MenuHighlight : Theme.MenuFill
            ),
            onmousedown: _ =>
            {
                for (var i = 0; i < state.Rows.Value.Count; i++)
                {
                    if (state.Rows.Value[i].Id == row.Id)
                        state.Cursor.Value = i;
                }
            },
            children:
            [
                Sx.View(
                    style: () => Sx.Styles(flexGrow: 1, minWidth: 0, flexDirection: FlexDirection.Column),
                    children:
                    [
                        Sx.Text(
                            layout: () => Sx.Styles(width: 100.Percent()),
                            style: () => Sx.WrappingText(
                                fontSize: 16,
                                fontStyle: FontStyle.Bold,
                                fontFamily: FontFamily.Adventure,
                                foregroundColor: Theme.MenuBlue
                            ),
                            text: () => row.Name
                        ),
                        Sx.Text(
                            layout: () => Sx.Styles(width: 100.Percent()),
                            style: () => Sx.WrappingText(fontSize: 11, foregroundColor: Theme.MenuDim),
                            text: () => row.Detail
                        )
                    ]
                ),
                MenuButton.Create(
                    () => "PLAY",
                    () => actions.Play(row),
                    size: ButtonSize.Sm,
                    name: () => "Community play " + row.Name,
                    style: () => Sx.Styles(flexShrink: 0)
                )
            ]
        );
    }
}
