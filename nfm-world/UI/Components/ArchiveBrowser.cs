using System.Net.Http;
using System.Text.Json;
using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.DriverInterface.UI;
using NFMWorld.Graphics;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorld.Util;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

#if NFMW_PREVIEW
internal static class ArchiveBrowser
{
    public static void Open(AssetKind? type = null, Action? changed = null, bool organize = false)
    {
    }
}
#else
internal sealed class ArchiveBrowser : IDisposable
{
    private static readonly string[] Types = ["All types", "Cars", "Stages", "Stage pieces", "Wheels", "Textures"];
    private static readonly string[] Sorts = ["Most Recent", "Recently Updated", "Most Popular", "Top Rated All Time",
        "Most Votes"];

    private static readonly string[] SortKeys = ["recent", "updated", "popular", "rated", "votes"];
    private static readonly string[] Times = ["All Time", "Today", "This Week", "This Month", "Last 3 Months", "Last 6 Months",
        "This Year"];

    private static readonly string[] TimeKeys = ["all", "today", "week", "month", "three_months", "six_months", "year"];
    private static readonly Color Canvas = new(13, 22, 40);
    private static readonly Color Card = new(21, 35, 59);
    private static readonly Color ImageFill = new(29, 47, 76);
    private const int PageSize = 24;
    private const int FilterWidth = 210;

    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _request;
    private readonly Signal<ArchiveBrowsePage> _page = new(new ArchiveBrowsePage([], 1, 1, 0));
    private readonly Signal<string> _query = new("");
    private readonly Signal<int> _type = new(0);
    private readonly Signal<int> _sort = new(0);
    private readonly Signal<int> _time = new(0);
    private readonly Signal<bool> _busy = new(false);
    private readonly Signal<string> _status = new("");
    private readonly Signal<SavedAssetEntry?> _selected = new(null);
    private readonly Signal<string> _category = new("");

    private sealed record CardPreview(SavedAssetEntry Entry, Signal<IImage?> Image);

    private readonly Signal<IReadOnlyList<CardPreview>> _cards = new([]);
    private readonly List<ITexture> _textures = [];
    private readonly SemaphoreSlim _thumbnailRequests = new(4);
    private readonly bool _fixedType;
    private readonly bool _organize;
    private readonly Action? _changed;
    private bool _dirty;
    private bool _mutating;
    private bool _disposed;
    private string _submittedQuery = "";
    private View? _scroll;
    internal View? Root { get; private set; }

    private static AccountManager Account => GameSparker.AccountManager;

    public static void Open(AssetKind? type = null, Action? changed = null, bool organize = false)
        => GameSparker.UiRenderer?.OpenArchiveBrowser(new ArchiveBrowser(type, changed, organize));

    private ArchiveBrowser(AssetKind? type, Action? changed, bool organize)
    {
        _fixedType = type.HasValue;
        if (type is { } kind)
            _type.Value = (int)kind + 1;
        _changed = changed;
        _organize = organize;
    }

    public void Start() => _ = LoadAsync(1);

    public void Close()
    {
        if (_mutating)
            return;
        GameSparker.UiRenderer?.CloseArchiveBrowser();
        if (_dirty)
            _changed?.Invoke();
    }

    public Node Build() => Root = Sx.View(
        name: () => "Archive browser",
        style: () => Sx.Styles(
            position: Position.Absolute,
            left: 0,
            right: 0,
            top: 0,
            bottom: 0,
            zIndex: 5000,
            flexDirection: FlexDirection.Column,
            paddingTop: 22,
            paddingBottom: 22,
            paddingLeft: 22,
            paddingRight: 22,
            gapRow: 14,
            backgroundColor: Canvas
        ),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 14, flexShrink: 0),
                children:
                [
                    MenuButton.Create(() => "BACK", Close, size: ButtonSize.Sm),
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontFamily: FontFamily.Adventure,
                            fontSize: 28,
                            foregroundColor: Theme.MenuBlue
                        ),
                        text: () => _organize ? "ORGANIZE SAVED CARS" : "ARCHIVE BROWSER"
                    )
                ]
            ),
            Sx.View(
                style: () => Sx.Styles(gapColumn: 16, flexGrow: 1, minHeight: 0),
                children: [Filters(), Results()]
            )
        ]
    );

    private Node Filters() => Sx.View(
        style: () => Sx.Styles(
            width: FilterWidth + 34,
            flexShrink: 0,
            flexDirection: FlexDirection.Column,
            backgroundColor: Card,
            borderRadius: 6,
            paddingTop: 13,
            paddingBottom: 13,
            paddingLeft: 13,
            paddingRight: 21,
            gapRow: 8,
            overflow: Overflow.Scroll
        ),
        children:
        [
            Label(() => "Search"),
            Field(_query, _organize ? "Name or category" : "Name, #tag or @creator", Submit),
            Sx.Show(() => !_fixedType, () => Filter("Asset type", Types, _type)),
            Sx.Show(() => _fixedType && !_organize, () => Label(() => Types[_type.Value], true)),
            Sx.Show(() => !_organize, () => Filter("Sort order", Sorts, _sort)),
            Sx.Show(() => !_organize && _sort.Value != 3, () => Filter("Time frame", Times, _time)),
            MenuButton.Create(() => "SEARCH", Submit, size: ButtonSize.Sm),
            Sx.Show(() => !Account.LoggedIn, () => Label(() => "Sign in to save assets.")),
            Sx.Show(() => _selected.Value is not null, Details)
        ]
    );

    private Node Filter(string label, string[] options, Signal<int> value) => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 4, flexShrink: 0),
        children:
        [
            Label(() => label),
            Controls.Dropdown(
                () => options,
                () => value.Value,
                index =>
                {
                    value.Value = index;
                    Submit();
                },
                width: FilterWidth,
                compact: true
            )
        ]
    );

    private Node Details() => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 7, marginTop: 12, flexShrink: 0),
        children:
        [
            Label(() => _selected.Value?.Asset.Name ?? "", true),
            Sx.Show(
                () => !string.IsNullOrWhiteSpace(_selected.Value?.Asset.Description),
                () => Label(() => _selected.Value?.Asset.Description ?? "")
            ),
            Sx.Show(
                () => _selected.Value is { Category: not null, Asset.Type: "Car" },
                () => Sx.View(
                    style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 6),
                    children:
                [
                    Label(() => "Garage category"),
                    Field(_category, "Uncategorized", SaveCategory),
                    BrowserButton("SET CATEGORY", SaveCategory, () => !_busy.Value)
                ]
                )
            )
        ]
    );

    private Node Results() => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, gapRow: 8, flexGrow: 1, minWidth: 0, minHeight: 0),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(gapColumn: 8, alignItems: Align.Center, flexShrink: 0),
                children:
                [
                    Sx.View(
                        style: () => Sx.Styles(flexGrow: 1),
                        children: Label(() =>
                        _busy.Value ? "Loading Archive…" : $"{_page.Value.Count} assets")
                    ),
                    BrowserButton(
                        "PREVIOUS",
                        () => _ = LoadAsync(_page.Value.Page - 1),
                        () => !_busy.Value && _page.Value.Page > 1
                    ),
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 12,
                            foregroundColor: Theme.MenuTextBlue,
                            horizontalAlignment: TextHorizontalAlignment.Center
                        ),
                        text: () => $"Page {_page.Value.Page} of {_page.Value.Pages}",
                        layout: () => Sx.Styles(minWidth: 84, flexShrink: 0)
                    ),
                    BrowserButton(
                        "NEXT",
                        () => _ = LoadAsync(_page.Value.Page + 1),
                        () => !_busy.Value && _page.Value.Page < _page.Value.Pages
                    )
                ]
            ),
            Sx.Show(() => _status.Value.Length > 0, () => Label(() => _status.Value)),
            Sx.Show(
                () => !_busy.Value && _page.Value.Count == 0 && _status.Value.Length == 0,
                () => Label(() => "No assets match your search.")
            ),
            Sx.Show(
                () => _cards.Value.Count > 0,
                () => _scroll = Sx.View(
                    style: () => Sx.Styles(flexGrow: 1, minHeight: 0, overflow: Overflow.Scroll, paddingRight: 8),
                    children: Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexWrap: Wrap.Wrap,
                            gapColumn: 12,
                            gapRow: 12
                        ),
                        children: [Sx.For(() => _cards.Value, (card, _) => AssetCard(card))]
                    )
                )
            )
        ]
    );

    private Node AssetCard(CardPreview card)
    {
        var entry = card.Entry;
        var typeLabel = entry.Asset.Type == "StagePiece" ? "Stage piece" : entry.Asset.Type;
        var picture = Sx.View(
            style: () => Sx.Styles(width: 100.Percent(), height: 108, flexShrink: 0, backgroundColor: ImageFill),
            children: (Func<object?>)(() => card.Image.Value is { } texture
                ? new Image { ImageData = texture, Styles = Sx.Styles(width: 100.Percent(), height: 100.Percent()) }
                : null)
        );

        return Sx.View(
            name: () => $"Archive asset {entry.Asset.Id}",
            style: () => Sx.Styles(
                width: 210,
                flexShrink: 0,
                flexDirection: FlexDirection.Column,
                gapRow: 6,
                paddingTop: 8,
                paddingBottom: 8,
                paddingLeft: 8,
                paddingRight: 8,
                backgroundColor: Card,
                borderRadius: 6,
                borderTop: 1,
                borderBottom: 1,
                borderLeft: 1,
                borderRight: 1,
                borderColor: _selected.Value?.Asset.Id == entry.Asset.Id ? Theme.MenuBlue : Theme.MenuBorder
            ),
            onmousedown: _ => Select(entry),
            children:
            [
                picture,
                Label(() => entry.Asset.Name, true),
                Label(() => entry.Asset.AuthorByline ?? "Archive"),
                Label(() => entry.Stars > 0
                    ? $"{typeLabel} · {entry.Stars:F1} ★ · {entry.Downloads} downloads"
                    : $"{typeLabel} · {entry.Downloads} downloads"),
                Sx.Show(() => entry.Category is { Length: > 0 }, () => Label(() => entry.Category!)),
                Sx.View(
                    style: () => Sx.Styles(gapColumn: 5, justifyContent: Justify.SpaceBetween),
                    children:
                    [
                        Sx.Show(
                            () => entry.Asset.Eligible && entry.Asset.Type is "Car" or "Stage" or "StagePiece",
                            () => BrowserButton(
                                entry.Category is not null ? "REMOVE" : "SAVE",
                                () => _ = UpdateEntryAsync(entry, entry.Category is null),
                                () => !_busy.Value && Account.LoggedIn
                            )
                        ),
                        Sx.Show(
                            () => entry is { Category: not null, Asset.Type: "Car" },
                            () => BrowserButton("CATEGORY", () => Select(entry), () => !_busy.Value)
                        )
                    ]
                )
            ]
        );
    }

    private static Node Label(Func<string> text, bool title = false) => Sx.Text(
        style: () => Sx.WrappingText(
            fontSize: title ? 15 : 12,
            fontStyle: title ? FontStyle.Bold : FontStyle.Plain,
            foregroundColor: title ? Theme.TextPrimary : Theme.MenuDim
        ),
        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
        text: text
    );

    private static Node Field(Signal<string> value, string placeholder, Action submit) => Sx.TextInput(
        style: () => Sx.Styles(
            height: 32,
            paddingLeft: 8,
            backgroundColor: Canvas,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: Theme.MenuBorder,
            borderRadius: 4,
            flexShrink: 0
        ),
        text: () => value.Value,
        onchange: text => value.Value = text,
        placeholder: () => placeholder,
        onsubmit: _ => submit()
    );

    private static Node BrowserButton(string label, Action action, Func<bool> enabled)
        => MenuButton.Create(
            () => label,
            () =>
            {
                if (enabled())
                    action();
            },
            size: ButtonSize.Sm,
            style: () => Sx.Styles(flexShrink: 0, opacity: enabled() ? 1 : 0.45f)
        );

    private void Select(SavedAssetEntry entry)
    {
        _selected.Value = entry;
        _category.Value = entry.Category ?? "";
    }

    private void Submit()
    {
        if (_mutating)
            return;
        _submittedQuery = _query.Value;
        _ = LoadAsync(1);
    }

    private async Task LoadAsync(int page, bool resetScroll = true)
    {
        if (_disposed)
            return;

        _request?.Cancel();
        _request?.Dispose();
        var request = _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = request.Token;
        var selectedId = _selected.Value?.Asset.Id;
        _busy.Value = true;
        _status.Value = "";
        var type = _type.Value;

        try
        {
            var result = _organize
                ? await LoadOrganizerAsync(page, _submittedQuery, ct)
                : await Account.BrowseAssetsAsync(
                    _submittedQuery,
                    type == 0 ? null : AssetKinds.Name((byte)(type - 1)),
                    SortKeys[_sort.Value],
                    TimeKeys[_time.Value],
                    page,
                    ct
                );
            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested)
                return;

            if (resetScroll && _scroll is not null)
                _scroll.ScrollTop = 0;
            ReleaseImages();
            _page.Value = result;
            _cards.Value = result.Items.Select(entry => new CardPreview(entry, new Signal<IImage?>(null))).ToArray();
            _selected.Value = null;
            if (result.Items.FirstOrDefault(entry => entry.Asset.Id == selectedId) is { } selected)
                Select(selected);
            foreach (var card in _cards.Value)
                if (card.Entry.ThumbnailRevision.HasValue && ContentHashes.IsCanonical(card.Entry.Asset.ContentHash))
                    _ = LoadThumbnailAsync(card.Entry, card.Image, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            await LoadingWork.NextFrame;
            if (!ct.IsCancellationRequested)
                _status.Value = "Could not load the Archive. Try again.";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                _busy.Value = false;
        }
    }

    private static async Task<ArchiveBrowsePage> LoadOrganizerAsync(int page, string query, CancellationToken ct)
    {
        var saved = await Account.ListSavedAssetsAsync(AssetKind.Car, ct);
        var filtered = saved.Where(entry => entry.Asset.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                                            || entry.Category?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                                            == true
        )
            .OrderBy(entry => entry.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Asset.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var pages = Math.Max(1, (filtered.Length + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pages);

        return new ArchiveBrowsePage(filtered.Skip((page - 1) * PageSize).Take(PageSize).ToArray(), page, pages, filtered.Length);
    }

    private async Task LoadThumbnailAsync(SavedAssetEntry entry, Signal<IImage?> image, CancellationToken ct)
    {
        try
        {
            await _thumbnailRequests.WaitAsync(ct);
            byte[] bytes;

            try
            {
                bytes = await Account.GetArchiveThumbnailAsync(entry, ct);
            }
            finally
            {
                _thumbnailRequests.Release();
            }

            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested)
                return;
            using var stream = new MemoryStream(bytes, writable: false);
            var texture = TextureLoader.LoadFromStream(GameSparker.GraphicsDevice, stream);
            _textures.Add(texture);
            image.Value = new TextureImage(texture);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or InvalidOperationException or OperationCanceledException)
        {
        }
    }

    private void SaveCategory()
    {
        if (_selected.Value is { Category: not null, Asset.Type: "Car" } entry)
        {
            var category = _category.Value.Trim();
            _ = MutateAsync(
                entry with { Category = category },
                ct => Account.CategorizeSavedCarAsync(entry.Asset.Id, category, ct)
            );
        }
    }

    private Task UpdateEntryAsync(SavedAssetEntry entry, bool save)
        => MutateAsync(entry with { Category = save ? "" : null }, ct => Account.SetSavedAssetAsync(entry.Asset.Id, save, ct));

    private async Task MutateAsync(SavedAssetEntry updated, Func<CancellationToken, Task> update)
    {
        if (_busy.Value)
            return;
        _busy.Value = true;
        _mutating = true;
        _status.Value = "";

        try
        {
            await update(_lifetime.Token);
            await LoadingWork.NextFrame;
            _dirty = true;
            _mutating = false;

            if (_disposed)
                return;

            if (_organize)
            {
                await LoadAsync(_page.Value.Page, resetScroll: false);

                return;
            }

            _cards.Value = _cards.Value.Select(card => card.Entry.Asset.Id == updated.Asset.Id
                ? card with { Entry = updated }
                : card).ToArray();
            Select(updated);
            _busy.Value = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException)
        {
            await LoadingWork.NextFrame;

            if (_disposed)
                return;
            _mutating = false;
            _status.Value = ex.Message;
            _busy.Value = false;
        }
    }

    private void ReleaseImages()
    {
        foreach (var card in _cards.Value)
            card.Image.Value = null;
        foreach (var texture in _textures)
            texture.Dispose();
        _textures.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        _lifetime.Cancel();
        _request?.Dispose();
        _lifetime.Dispose();
        ReleaseImages();
    }
}
#endif
