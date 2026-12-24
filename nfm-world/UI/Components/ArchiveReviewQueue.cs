#if !NFMW_PREVIEW
using System.Net;
using System.Net.Http;
using System.Text.Json;
using NFMWorld.Accounts;
using NFMWorld.Gameplay;
using NFMWorld.Reactor;
using NFMWorld.Reactor.Sx;
using NFMWorldLibrary;
using SignalsDotnet;

namespace NFMWorld.UI.Components;

internal sealed record ArchiveReviewLocation(string Query, int? Cursor, int?[] Previous);

internal sealed class ArchiveReviewQueue : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Signal<AssetReviewPage> _page = new(new AssetReviewPage([], null));
    private readonly Signal<string> _status = new("");
    private readonly Signal<bool> _loading = new(false);
    private readonly Stack<int?> _previous = new();
    private int? _cursor;
    private string _search = "";
    private string _query = "";
    private View? _list;

    private static AccountManager Account => GameSparker.AccountManager;

    public ArchiveReviewQueue(ArchiveReviewLocation? location)
    {
        if (location is null)
            return;
        _query = _search = location.Query;
        _cursor = location.Cursor;
        foreach (var cursor in location.Previous.Reverse())
            _previous.Push(cursor);
    }

    public void Start() => _ = LoadAsync(_cursor);

    public View Build() => Sx.View(
        style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexGrow: 1, minHeight: 0, gapRow: 12),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(alignItems: Align.Center, gapColumn: 10, flexShrink: 0),
                children:
                [
                    Sx.TextInput(
                        text: () => _search,
                        onchange: value => _search = value,
                        placeholder: () => "Name, owner or ID",
                        onsubmit: _ => Search(),
                        style: () => Sx.Styles(width: 260, height: 34, paddingLeft: 8)
                    ),
                    MenuButton.Create(() => "SEARCH", Search, size: ButtonSize.Sm),
                    Sx.Show(
                        () => !_loading.Value && _previous.Count > 0,
                        () => MenuButton.Create(() => "PREVIOUS", Previous, size: ButtonSize.Sm)
                    ),
                    Sx.Show(
                        () => !_loading.Value && _page.Value.NextCursor is not null,
                        () => MenuButton.Create(() => "NEXT", Next, size: ButtonSize.Sm)
                    )
                ]
            ),
            Sx.Text(
                text: () => _status.Value,
                style: () => Sx.TextStyles(fontSize: 14, foregroundColor: Theme.MenuDim)
            ),
            _list = Sx.View(
                style: () => Sx.Styles(
                    flexDirection: FlexDirection.Column,
                    flexGrow: 1,
                    minHeight: 0,
                    paddingRight: 8,
                    gapRow: 6,
                    overflow: Overflow.Scroll
                ),
                children: Sx.For(() => _page.Value.Items, (asset, _) => Row(asset))
            )
        ]
    );

    private Node Row(AssetForReview asset) => Sx.View(
        style: () => Sx.Styles(
            alignItems: Align.Center,
            gapColumn: 10,
            flexShrink: 0,
            paddingLeft: 12,
            paddingRight: 12,
            paddingTop: 8,
            paddingBottom: 8,
            backgroundColor: Theme.MenuFill,
            borderRadius: 4
        ),
        children:
        [
            Sx.View(
                style: () => Sx.Styles(flexDirection: FlexDirection.Column, flexGrow: 1, minWidth: 0),
                children:
                [
                    Sx.Text(
                        text: () => asset.Name,
                        style: () => Sx.WrappingText(fontSize: 16, foregroundColor: Theme.TextPrimary)
                    ),
                    Sx.Text(
                        text: () => $"#{asset.Id} · {(asset.Type == "StagePiece" ? "Stage piece" : asset.Type)}"
                                    + (asset.Owner is { } owner ? $" · {owner}" : "")
                                    + (asset.IsReplacement ? " · Pending replacement" : ""),
                        style: () => Sx.WrappingText(fontSize: 13, foregroundColor: Theme.MenuDim)
                    )
                ]
            ),
            MenuButton.Create(
                () => asset.Type == "Texture" ? "PREVIEW" : "PREVIEW IN 3D",
                () => Preview(asset),
                size: ButtonSize.Sm,
                style: () => Sx.Styles(flexShrink: 0)
            ),
            asset.Type is "Car" or "Stage" ? MenuButton.Create(
                () => "TEST DRIVE",
                () => _ = TestDriveAsync(asset),
                size: ButtonSize.Sm,
                style: () => Sx.Styles(flexShrink: 0)
            )
            : null
        ]
    );

    private Action ReturnToQueue()
    {
        var location = new ArchiveReviewLocation(_query, _cursor, _previous.ToArray());

        return () => ArchiveBrowser.OpenReview(location);
    }

    private void Preview(AssetForReview asset)
    {
        if (_lifetime.IsCancellationRequested || _loading.Value)
            return;
        var mode = asset.Type switch
        {
            "Stage" => ArchivePreviewMode.Stage,
            "Texture" => ArchivePreviewMode.Texture,
            _ => ArchivePreviewMode.Model
        };
        var request = new ArchivePreviewRequest(mode, asset.ContentHash, null);
        GameSparker.PushPhase(
            new ArchivePreviewPhase(
                request,
                asset.Name,
                ct => Account.DownloadAssetReviewAsync(asset, ct),
                ReturnToQueue()
            )
        );
    }

    private async Task TestDriveAsync(AssetForReview asset)
    {
        if (_lifetime.IsCancellationRequested || _loading.Value)
            return;
        var ct = _lifetime.Token;
        _loading.Value = true;
        _status.Value = "Preparing the test drive…";

        try
        {
            await ArchiveReviewTestDrive.OpenAsync(asset, ReturnToQueue(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            if (!ct.IsCancellationRequested)
                _status.Value = ex.Message;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                _loading.Value = false;
        }
    }

    private void Search()
    {
        if (_loading.Value)
            return;
        _query = _search.Trim();
        _previous.Clear();
        _ = LoadAsync(null);
    }

    private void Next()
    {
        if (_loading.Value || _page.Value.NextCursor is not { } next)
            return;
        _previous.Push(_cursor);
        _ = LoadAsync(next);
    }

    private void Previous()
    {
        if (!_loading.Value && _previous.TryPop(out var previous))
            _ = LoadAsync(previous);
    }

    private async Task LoadAsync(int? cursor)
    {
        if (_lifetime.IsCancellationRequested)
            return;
        var ct = _lifetime.Token;
        _cursor = cursor;
        _loading.Value = true;
        _page.Value = new AssetReviewPage([], null);
        _status.Value = "Loading pending assets…";

        try
        {
            var result = await Account.ListAssetReviewsAsync(_query, cursor, ct);
            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested)
                return;
            if (_list is not null)
                _list.ScrollTop = 0;
            _page.Value = result;
            _status.Value = result.Items.Length == 0 ? "No pending assets match your search." : "";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            await LoadingWork.NextFrame;

            if (ct.IsCancellationRequested)
                return;

            Logging.Warning($"Could not load the review queue from {Account.ReviewArchiveHost}: {ex.Message}");
            _status.Value = ex switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
                    "Your Archive session expired. Sign in again to review assets.",
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
                    "The signed-in Archive account needs moderator or administrator access.",
                _ => "The review queue is unavailable. Try again later."
            };
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                _loading.Value = false;
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
#endif
