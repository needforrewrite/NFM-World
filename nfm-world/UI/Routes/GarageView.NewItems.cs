using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.UI.Components;
using NFMWorldLibrary.Cosmetics;
using SignalsDotnet;

namespace NFMWorld.UI.Routes;

public static partial class GarageView
{
    private sealed record Reward(CosmeticItem Item, string Reason);

    private sealed record RewardPage(Reward[] Batch, int Index);

    private static readonly Signal<RewardPage?> NewItems = new(null);
    private static string? _reviewAccount;

    internal static Node NewItemBadge() => Sx.Show(
        () => CosmeticInventory.PendingCount.Value > 0,
        () => Sx.View(
            style: () => Sx.Styles(
                backgroundColor: new Color(255, 206, 47),
                border: 2,
                borderColor: SignPalette.Ink,
                borderRadius: 6,
                minWidth: 30,
                padding: (1, 7),
                justifyContent: Justify.Center,
                pointerEvents: false
            ),
            children: Sx.Text(
                style: () => Sx.TextStyles(fontSize: 16, fontStyle: FontStyle.Bold, foregroundColor: SignPalette.Ink),
                text: () => CosmeticInventory.PendingCount.Value.ToString()
            )
        )
    );

    internal static void OpenNewItems()
    {
        _reviewAccount = GameSparker.AccountManager.ActiveAccount?.Username;
        SyncNewItems();
    }

    internal static void SyncNewItems()
    {
        if (_reviewAccount == null)
            return;

        if (_reviewAccount != GameSparker.AccountManager.ActiveAccount?.Username)
        {
            CloseNewItems();

            return;
        }

        if (CosmeticInventory.Current is not { Owned: { } owned } inventory)
            return;

        var pending = owned.Where(info => info.New).ToDictionary(info => info.Id);
        var current = NewItems.Value;
        var selectedId = current?.Batch[current.Index].Item.Id;
        var batch = new List<Reward>(pending.Count);

        // Keep the existing page order even when a new grant has a lower catalog id.
        if (current != null)
            foreach (var reward in current.Batch)
                if (pending.Remove(reward.Item.Id))
                    batch.Add(reward);

        foreach (var item in inventory.Items)
            if (pending.TryGetValue(item.Id, out var info))
                batch.Add(new Reward(item, info.From));

        if (batch.Count == 0)
        {
            CloseNewItems();

            return;
        }

        if (current != null && batch.SequenceEqual(current.Batch))
            return;

        var index = batch.FindIndex(reward => reward.Item.Id == selectedId);
        NewItems.Value = new RewardPage(batch.ToArray(), Math.Max(0, index));
    }

    internal static void CloseNewItems()
    {
        _reviewAccount = null;
        NewItems.Value = null;
        CarThumbnails.EndReward();
    }

    private static void ContinueNewItems()
    {
        if (NewItems.Value is not { } page)
            return;
        var account = GameSparker.AccountManager;
        var sameAccount = account.ActiveAccount?.Username == _reviewAccount;
        CloseNewItems();
        if (sameAccount)
            _ = CosmeticInventory.MarkSeenAsync(account, page.Batch.Select(r => r.Item.Id).ToArray());
    }

    private static void StepNewItem(int delta)
    {
        if (NewItems.Value is { } page)
            NewItems.Value = page with { Index = (page.Index + delta + page.Batch.Length) % page.Batch.Length };
    }

    internal static bool HandleNewItemKey(Key key)
    {
        if (NewItems.Value == null)
            return false;

        switch (key)
        {
            case Key.Left: StepNewItem(-1); break;
            case Key.Right: StepNewItem(1); break;
            case Key.Enter: ContinueNewItems(); break;
            case Key.Escape: CloseNewItems(); break;
        }

        return true;
    }

    private static Node NewItemWindow() => Sx.For(
        each: () => NewItems.Value is { } page ? new[] { page } : [],
        row: (page, _) =>
        {
            var (item, reason) = page.Batch[page.Index];
            var accent = RarityColor(item);
            CarThumbnails.RequestForNotice(item);
            var orbit = CarThumbnails.BeginReward(item);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var last = System.Numerics.Vector2.Zero;
            var skin = item.Kind == CosmeticKind.Skin;
            var size = orbit == null ? 224 : 272;

            Node? Arrow(string label, int delta) => page.Batch.Length < 2 ? null : Button.Create(
                () => label,
                () => StepNewItem(delta),
                style: () => Sx.Styles(width: 48, height: 48),
                textStyle: () => Sx.TextStyles(fontSize: 24)
            );

            return Sx.View(
                name: () => "Garage new items",
                style: () => Sx.Styles(
                    position: Position.Absolute,
                    inset: 0,
                    zIndex: 1000,
                    backgroundColor: new Color(3, 8, 24, 200),
                    alignItems: Align.Center,
                    justifyContent: Justify.Center
                ),
                onmousedown: e => e.StopPropagation(),
                children: Sx.View(
                    style: () => SignUi.PanelStyle.Over(
                        Sx.Styles(
                            width: 740,
                            maxWidth: 94.Percent(),
                            flexDirection: FlexDirection.Column,
                            borderColor: accent
                        )
                    ),
                    children: [
                        Sx.View(
                            style: () => Sx.Styles(
                                backgroundColor: accent,
                                cutTopRight: 10,
                                padding: (6, 18),
                                alignItems: Align.Center,
                                justifyContent: Justify.SpaceBetween
                            ),
                            children: [
                                Sx.Text(style: () => Signs.Label(24, SignPalette.Ink), text: () => "NEW ITEM"),
                                Sx.Text(
                                    style: () => Signs.Label(18, SignPalette.Ink),
                                    text: () => $"{page.Index + 1} / {page.Batch.Length}"
                                )
                            ]
                        ),
                        Sx.View(
                            style: () => Sx.Styles(
                                position: Position.Relative,
                                overflow: Overflow.Hidden,
                                padding: 18,
                                alignItems: Align.Center,
                                justifyContent: Justify.Center,
                                backgroundColor: Color.Lerp(SignPalette.Panel, accent, 0.36f)
                            ),
                            children: [
                                new UnlockFlourish.Rays(
                                    accent,
                                    () => 1f
                                          + (float)System.Diagnostics.Stopwatch
                                        .GetElapsedTime(started).TotalSeconds
                                          * 0.35f
                                )
                                {
                                    Styles = Sx.Styles(position: Position.Absolute, inset: 0, pointerEvents: false)
                                },
                                Arrow("<", -1),
                                Sx.View(
                                    style: () => Sx.Styles(
                                        flexGrow: 1,
                                        minWidth: 0,
                                        height: 272,
                                        alignItems: Align.Center,
                                        justifyContent: Justify.Center
                                    ),
                                    onmousedown: e => last = e.Position,
                                    onmousedrag: e =>
                                    {
                                        if (orbit == null || e.Button != (byte)MouseButton.Primary)
                                            return;
                                        var delta = (e.Position - last) / Math.Max(0.01f, TheGraphics.G.Scale);
                                        last = e.Position;
                                        orbit.Drag(delta.X, delta.Y);
                                    },
                                    children: Sx.View(
                                        style: () => Sx.Styles(
                                            width: skin ? size * 2 : size,
                                            maxWidth: 100.Percent(),
                                            flexDirection: FlexDirection.Column,
                                            justifyContent: Justify.Center,
                                            pointerEvents: false
                                        ),
                                        children: orbit == null ? ItemPicture(item) : Sx.Show(
                                            () => orbit.Image.Value != null,
                                            () => new NFMWorld.DriverInterface.UI.Image
                                            {
                                                ImageData = orbit.Image.Value,
                                                Styles = Sx.Styles(width: 100.Percent(), aspectRatio: skin ? 2 : 1)
                                            },
                                            () => new LoadingSpinner { Styles = Sx.Styles(width: 100.Percent(), height: size) }
                                        )
                                    )
                                ),
                                Arrow(">", 1),
                                orbit == null ? null : Sx.Text(
                                    style: () => Sx.TextStyles(fontSize: 11, foregroundColor: TextBlue),
                                    layout: () => Sx.Styles(position: Position.Absolute, bottom: 6, pointerEvents: false),
                                    text: () => "Drag to rotate"
                                )
                            ]
                        ),
                        Sx.View(
                            style: () => Sx.Styles(padding: 18, gapColumn: 14, alignItems: Align.Center),
                            children: [
                                Sx.View(
                                    style: () => Sx.Styles(
                                        flexDirection: FlexDirection.Column,
                                        flexGrow: 1,
                                        minWidth: 0,
                                        gapRow: 4
                                    ),
                                    children: [
                                        Sx.Text(style: () => Signs.Label(22, accent), text: () => item.Name),
                                        Sx.Text(
                                            style: () => Sx.WrappingText(fontSize: 13, foregroundColor: TextBlue),
                                            text: () => reason
                                        )
                                    ]
                                ),
                                Button.Create(() => "CONTINUE", ContinueNewItems, ButtonVariant.Primary)
                            ]
                        )
                    ]
                )
            );
        }
    );
}
