using System.Net.Http;
using System.Text.Json;
using NFMWorld.Accounts;
using NFMWorld.DriverInterface;
using NFMWorld.DriverInterface.DriverInterface;
using NFMWorld.DriverInterface.UI;
using NFMWorld.Gameplay;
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
    public static void Open(AssetKind? type = null, Action? changed = null)
    {
    }
}
#else
internal sealed class ArchiveBrowser : IDisposable
{
    private static readonly (string Label, AssetKind? Kind)[] Kinds =
    [
        ("All types", null),
        ("Cars", AssetKind.Car),
        ("Stages", AssetKind.Stage),
        ("Stage pieces", AssetKind.StagePiece),
        ("Wheels", AssetKind.Wheel),
        ("Skins", AssetKind.Skin),
        ("Textures", AssetKind.Texture),
        ("Gamemodes", AssetKind.Gamemode),
        ("AI", AssetKind.Ai),
        ("Campaigns", AssetKind.Campaign)
    ];

    private static readonly string[] Types = [.. Kinds.Select(kind => kind.Label)];
    private static readonly string[] Sorts = ["Most Recent", "Recently Updated", "Most Popular", "Top Rated All Time",
        "Most Votes"];

    private static readonly string[] SortKeys = ["recent", "updated", "popular", "rated", "votes"];
    private static readonly string[] Times = ["All Time", "Today", "This Week", "This Month", "Last 3 Months", "Last 6 Months",
        "This Year"];

    private static readonly string[] TimeKeys = ["all", "today", "week", "month", "three_months", "six_months", "year"];
    private static readonly Color Canvas = new(13, 22, 40);
    private static readonly Color Card = new(21, 35, 59);
    private static readonly Color ImageFill = new(29, 47, 76);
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

    // Sx.For keys each card by reference. Signal equality and hashing change with their value.
    private sealed class CardPreview(SavedAssetEntry entry)
    {
        public SavedAssetEntry Entry { get; } = entry;
        public Signal<IImage?> Image { get; } = new();
        public Signal<bool> Saved { get; } = new(entry.Category is not null);
        public Signal<int?> SaveCount { get; } = new(entry.SaveCount);
    }

    private readonly Signal<IReadOnlyList<CardPreview>> _cards = new([]);
    private readonly List<ITexture> _textures = [];
    private readonly SemaphoreSlim _thumbnailRequests = new(4);
    private readonly bool _fixedType;
    private readonly Action? _changed;
    private readonly ArchiveReviewQueue? _review;
    private bool _dirty;
    private bool _mutating;
    private bool _disposed;
    private string _submittedQuery = "";
    private View? _scroll;
    internal View? Root { get; private set; }

    private static AccountManager Account => GameSparker.AccountManager;

    public static void Open(AssetKind? type = null, Action? changed = null)
        => GameSparker.UiRenderer?.OpenArchiveBrowser(new ArchiveBrowser(type, changed));

    internal static void OpenReview(ArchiveReviewLocation? location = null)
    {
        if (Account.ActiveAccount?.IsStaff == true)
            GameSparker.UiRenderer?.OpenArchiveBrowser(new ArchiveBrowser(null, null, new ArchiveReviewQueue(location)));
        else
            Open();
    }

    private ArchiveBrowser(AssetKind? type, Action? changed, ArchiveReviewQueue? review = null)
    {
        _fixedType = type.HasValue;
        if (type is not null)
            _type.Value = Math.Max(0, Array.FindIndex(Kinds, kind => kind.Kind == type));
        _changed = changed;
        _review = review;
    }

    public void Start()
    {
        if (_review is not null)
            _review.Start();
        else
            _ = LoadAsync(1);
    }

    public void Close()
    {
        if (_mutating)
            return;

        if (_review is not null)
        {
            Open();

            return;
        }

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
                    MenuButton.Create(
                        () => "BACK",
                        Close,
                        size: ButtonSize.Sm,
                        style: () => Sx.Styles(flexShrink: 0)
                    ),
                    Sx.Text(
                        style: () => UiTheme.Current.DialogTitle.Over(Sx.TextStyles(fontSize: 28)),
                        text: () => _review is null ? "ARCHIVE BROWSER" : "PENDING VERIFICATION"
                    ),
                    Sx.Show(
                        () => _review is null && !_fixedType && Account.ActiveAccount?.IsStaff == true,
                        () => MenuButton.Create(
                            () => "PENDING VERIFICATION",
                            () =>
                            {
                                if (!_mutating)
                                    OpenReview();
                            },
                            size: ButtonSize.Sm
                        )
                    )
                ]
            ),
            _review?.Build()
                     ?? Sx.View(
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
            Field(_query, "Name, #tag or @creator", Submit),
            Sx.Show(() => !_fixedType, () => Filter("Asset type", Types, _type)),
            Sx.Show(() => _fixedType, () => Label(() => Types[_type.Value], true)),
            Filter("Sort order", Sorts, _sort),
            Sx.Show(() => _sort.Value != 3, () => Filter("Time frame", Times, _time)),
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
                width: FilterWidth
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
                        () => "PREVIOUS",
                        () => _ = LoadAsync(_page.Value.Page - 1),
                        () => !_busy.Value && _page.Value.Page > 1
                    ),
                    Sx.Text(
                        style: () => Sx.TextStyles(
                            fontSize: 12,
                            foregroundColor: UiTheme.Current.Text,
                            horizontalAlignment: TextHorizontalAlignment.Center
                        ),
                        text: () => $"Page {_page.Value.Page} of {_page.Value.Pages}",
                        layout: () => Sx.Styles(minWidth: 84, flexShrink: 0)
                    ),
                    BrowserButton(
                        () => "NEXT",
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
                    style: () => Sx.Styles(
                        // Column: a row scroller stretches its single grid child to the viewport,
                        // so every wrapped row past the fold falls outside the scroll extent.
                        flexDirection: FlexDirection.Column,
                        flexGrow: 1,
                        minHeight: 0,
                        overflow: Overflow.Scroll,
                        paddingRight: 8
                    ),
                    children: Sx.View(
                        style: () => Sx.Styles(
                            width: 100.Percent(),
                            flexShrink: 0,
                            flexWrap: Wrap.Wrap,
                            alignContent: Align.FlexStart,
                            alignItems: Align.FlexStart,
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
                height: 286,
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
                borderColor: _selected.Value?.Asset.Id == entry.Asset.Id ? UiTheme.Current.Accent : UiTheme.Current.Border
            ),
            onmousedown: _ => _selected.Value = entry,
            children:
            [
                picture,
                CardLabel(() => card.SaveCount.Value is { } count
                    ? $"{RatingLabel(entry.Stars)}   ·   {count} saved"
                    : RatingLabel(entry.Stars), 16),
                Sx.View(
                    style: () => Sx.Styles(height: 52, flexDirection: FlexDirection.Column, flexShrink: 0),
                    children:
                    [
                        Sx.View(
                            style: () => Sx.Styles(maxHeight: 36, flexShrink: 0, overflow: Overflow.Hidden),
                            children: Label(() => entry.Asset.Name, title: true)
                        ),
                        CardLabel(() => entry.Asset.AuthorByline is { } author ? $"By {author}" : "Archive", 16)
                    ]
                ),
                CardLabel(() => $"{typeLabel} · {entry.Asset.SizeBytes / 1024} KB · {entry.Downloads} downloads", 30),
                Sx.View(
                    style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 8, flexShrink: 0),
                    children:
                    [
                        Sx.Show(
                            () => entry.Asset.Eligible
                                  && entry.Asset
                                .Type is "Car" or "Stage" or "StagePiece" or "Skin" or "Campaign",
                            () => BrowserButton(
                                () => card.Saved.Value ? "UNSAVE" : "SAVE",
                                () => _ = ToggleSavedAsync(card),
                                () => !_busy.Value && Account.LoggedIn,
                                width: 82
                            )
                        ),
                        Sx.Show(
                            () => entry.Asset
                                .Type is "Car" or "Stage" or "StagePiece" or "Wheel" or "Skin" or "Gamemode" or "Ai"
                                    or "Campaign",
                            () => BrowserButton(
                                () => "VIEW ONLINE",
                                () => ViewOnline(entry),
                                () => true,
                                width: 102
                            )
                        )
                    ]
                )
            ]
        );
    }

    private void ViewOnline(SavedAssetEntry entry)
    {
        void Open(bool suppressWarning)
        {
            if (_disposed)
                return;

            var result = Account.OpenAssetPreview(entry);
            if (!result.Success)
                _status.Value = result.Message ?? "Could not open the Archive page.";
            else if (suppressWarning && !SettingsMenu.DismissArchiveBrowserWarning())
                _status.Value = "Could not save your warning preference.";
        }

        if (SettingsMenu.ArchiveBrowserWarningDismissed)
            Open(false);
        else
            GameSparker.MessageWindow.ShowConfirmationWithCheckbox(
                "Open in browser",
                "This opens the asset in your default web browser and may minimize the game or switch focus away from it.",
                "Open",
                "Do not show again",
                Open
            );
    }

    private static string RatingLabel(double rating)
    {
        var filled = (int)Math.Round(Math.Clamp(rating, 0, 5), MidpointRounding.AwayFromZero);
        var stars = new string('★', filled) + new string('☆', 5 - filled);

        return rating > 0 ? $"{stars}  {rating:F1}" : stars;
    }

    private static Node CardLabel(Func<string> text, float height)
        => Sx.View(
            style: () => Sx.Styles(height: height, flexShrink: 0, overflow: Overflow.Hidden),
            children: Label(text)
        );

    private static Node Label(Func<string> text, bool title = false) => Sx.Text(
        style: () => Sx.WrappingText(
            fontSize: title ? 15 : 12,
            fontStyle: title ? FontStyle.Bold : FontStyle.Plain,
            foregroundColor: title ? Theme.TextPrimary : UiTheme.Current.TextMuted
        ),
        layout: () => Sx.Styles(width: 100.Percent(), flexShrink: 0),
        text: text
    );

    private static Node Field(Signal<string> value, string placeholder, Action submit) => Sx.TextInput(
        style: () => Sx.Styles(
            height: 32,
            paddingTop: 7,
            paddingBottom: 7,
            paddingLeft: 12,
            paddingRight: 12,
            backgroundColor: Canvas,
            borderTop: 1,
            borderBottom: 1,
            borderLeft: 1,
            borderRight: 1,
            borderColor: UiTheme.Current.Border,
            borderRadius: 4,
            flexShrink: 0
        ),
        text: () => value.Value,
        onchange: text => value.Value = text,
        placeholder: () => placeholder,
        onsubmit: _ => submit(),
        textStyle: () => Sx.TextStyles(fontSize: 13)
    );

    private static Node BrowserButton(Func<string> label, Action action, Func<bool> enabled, int? width = null)
        => MenuButton.Create(
            label,
            () =>
            {
                if (enabled())
                    action();
            },
            size: ButtonSize.Sm,
            style: () => Sx.Styles(
                width: width is { } fixedWidth ? MeasurementWidthHeight.Point(fixedWidth) : null,
                flexShrink: 0,
                opacity: enabled() ? 1 : 0.45f
            ),
            textStyle: width.HasValue ? () => Sx.TextStyles(fontSize: 13) : null
        );

    private void Submit()
    {
        if (_mutating)
            return;
        _submittedQuery = _query.Value;
        _ = LoadAsync(1);
    }

    private async Task LoadAsync(int page)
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
            var result = await Account.BrowseAssetsAsync(
                _submittedQuery,
                Kinds[type].Kind is { } kind ? AssetKinds.Name((byte)kind) : null,
                SortKeys[_sort.Value],
                TimeKeys[_time.Value],
                page,
                ct
            );
            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested)
                return;

            if (_scroll is not null)
                _scroll.ScrollTop = 0;
            ReleaseImages();
            _page.Value = result;
            _cards.Value = result.Items.Select(entry => new CardPreview(entry)).ToArray();
            _selected.Value = result.Items.FirstOrDefault(entry => entry.Asset.Id == selectedId);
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

    private async Task ToggleSavedAsync(CardPreview card)
    {
        if (_busy.Value)
            return;
        var save = !card.Saved.Value;
        _busy.Value = true;
        _mutating = true;
        _status.Value = "";

        try
        {
            var saveCount = await Account.SetSavedAssetAsync(card.Entry.Asset.Id, save, _lifetime.Token);
            await LoadingWork.NextFrame;
            _dirty = true;
            _mutating = false;

            if (_disposed)
                return;

            card.Saved.Value = save;
            card.SaveCount.Value = saveCount;
            _selected.Value = card.Entry;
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
        _review?.Dispose();
        _lifetime.Cancel();
        _request?.Dispose();
        _lifetime.Dispose();
        ReleaseImages();
    }
}
#endif
