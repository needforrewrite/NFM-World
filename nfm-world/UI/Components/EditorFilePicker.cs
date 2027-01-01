using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using SignalsDotnet;
using static NFMWorld.UI.Components.EditorControls;
using static NFMWorld.UI.Components.EditorPalette;

namespace NFMWorld.UI.Components;

internal static class EditorFilePicker
{
    public static Node Build(
        string asset,
        string directory,
        Func<bool> visible,
        Action close,
        Func<IReadOnlyList<string>> files,
        Action refresh,
        Signal<bool> openInNewTab,
        Action<string> open,
        Func<string, string> group,
        Func<string, string> label,
        Func<Styles>? modalStyle = null
    ) => Modal(
        visible,
        () =>
        {
            var search = new Signal<string>("");
            var matches = Sx.Computed(() =>
                {
                    var query = search.Value.Trim();

                    return files().Where(file => file.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                }
            );
            var groups = Sx.Computed(() => matches.Value.ToLookup(group, StringComparer.OrdinalIgnoreCase));

            return DialogPanel(
                () =>
                [
                    Sx.View(
                        style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 10),
                        children:
                        [
                            Sx.View(
                                style: () => Sx.Styles(alignItems: Align.FlexStart, gapColumn: 12),
                                children:
                                [
                                    Sx.View(
                                        style: () => Sx.Styles(flexGrow: 1, minWidth: 0),
                                        children: DialogTitle(
                                            $"OPEN {asset.ToUpperInvariant()}",
                                            $"Local {asset}s in {directory}"
                                        )
                                    ),
                                    Button.Create(
                                        () => "REFRESH",
                                        refresh,
                                        size: ButtonSize.Sm,
                                        style: () => Sx.Styles(minWidth: 94, flexShrink: 0),
                                        name: () => $"Refresh {asset}s"
                                    )
                                ]
                            ),
                            Controls.TextField(
                                () => search.Value,
                                value => search.Value = value,
                                () => $"Search {asset}s..."
                            ),
                            Controls.Checkbox(
                                () => openInNewTab.Value,
                                () => openInNewTab.Value = !openInNewTab.Value,
                                () => "Open in new tab"
                            )
                        ]
                    ),
                    FileList(
                        asset,
                        [
                            Sx.Show(
                                () => matches.Value.Length == 0,
                                () => Sx.Text(
                                    style: () => Sx.WrappingText(fontSize: 13, foregroundColor: new Color(255, 255, 255, 130)),
                                    layout: () => Sx.Styles(marginTop: 8, flexShrink: 0),
                                    text: () => search.Value.Trim().Length == 0
                                        ? $"No local {asset}s found."
                                        : $"No {asset}s match \"{search.Value.Trim()}\"."
                                )
                            ),
                            Sx.For(
                                each: () => groups.Value.Select(section => section.Key).Order(StringComparer.OrdinalIgnoreCase)
                                    .ToArray(),
                                row: (section, _) => Sx.View(
                                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexShrink: 0, gapRow: 2),
                                    children:
                                    [
                                        Sx.Text(
                                            style: () => Sx.WrappingText(
                                                fontSize: 11,
                                                fontStyle: FontStyle.Bold,
                                                foregroundColor: Blue
                                            ),
                                            layout: () => Sx.Styles(flexShrink: 0, marginTop: 6, marginBottom: 2),
                                            text: () => $"{(section.Length == 0 ? "MAIN FOLDER" : section.ToUpperInvariant())} · {groups.Value[section].Count()}"
                                        ),
                                        Sx.For(
                                            each: () => groups.Value[section].ToArray(),
                                            row: (file, _) => FileRow(file, label(file), () => open(file))
                                        )
                                    ]
                                )
                            )
                        ]
                    ),
                    Sx.View(
                        style: () => Sx.Styles(flexShrink: 0, alignItems: Align.Center, gapColumn: 10),
                        children:
                        [
                            Sx.Text(
                                style: () => Sx.TextStyles(fontSize: 11, foregroundColor: new Color(255, 255, 255, 120)),
                                layout: () => Sx.Styles(flexGrow: 1),
                                text: () => matches.Value.Length == 1 ? $"1 {asset}" : $"{matches.Value.Length} {asset}s"
                            ),
                            Button.Create(
                                () => "CANCEL",
                                close,
                                variant: ButtonVariant.Ghost,
                                style: () => Sx.Styles(minWidth: 100)
                            )
                        ]
                    )
                ],
                style: () => Sx.Styles(
                    width: 640,
                    maxWidth: "92%",
                    height: "76%",
                    maxHeight: 700,
                    gapRow: 10,
                    paddingTop: 20,
                    paddingBottom: 20,
                    paddingLeft: 22,
                    paddingRight: 22
                )
            );
        },
        close,
        style: modalStyle,
        name: () => $"Open {asset} dialog"
    );

    private static ScrollView FileList(string asset, Node[] children)
    {
        var list = new ScrollView
        {
            Name = $"{asset} files",
            Styles = Sx.Styles(
                flexGrow: 1,
                height: 0,
                minHeight: 0,
                overflow: Overflow.Scroll,
                flexDirection: FlexDirection.Column,
                gapRow: 2,
                paddingTop: 4,
                paddingBottom: 4,
                paddingRight: 8
            )
        };
        foreach (var child in children)
            list.AddChild(child);

        return list;
    }

    private static Node FileRow(string file, string label, Action open)
    {
        var hovered = new Signal<bool>(false);
        var row = Sx.View(
            name: () => $"Open file {file}",
            style: () => Sx.Styles(
                flexDirection: FlexDirection.Column,
                flexShrink: 0,
                paddingTop: 7,
                paddingBottom: 7,
                paddingLeft: 10,
                paddingRight: 10,
                borderRadius: 5,
                backgroundColor: hovered.Value ? new Color(55, 90, 150, 150) : Theme.Transparent
            ),
            onmouseenter: _ => hovered.Value = true,
            onmouseleave: _ => hovered.Value = false,
            onmousedown: e => { if (e.Button == MouseButton.Primary) open(); },
            children: Sx.Text(
                style: () => Sx.WrappingText(fontSize: 13, foregroundColor: hovered.Value ? new Color(255, 255, 255) : TextBlue),
                text: () => label
            )
        );

        return KeyboardNavigation.Bind(
            row,
            key => { if (key is not (Key.Enter or Key.Space)) return false; open(); return true; },
            focused => hovered.Value = focused
        );
    }
}
