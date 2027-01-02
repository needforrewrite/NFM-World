using System.Text.Json;
using NFMWorld.Gameplay;
using NFMWorld.Reactor;
using NFMWorld.UI.Components;
using NFMWorldLibrary;
using NFMWorldLibrary.Accounts;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;

namespace NFMWorld.Accounts;

/// <summary>The signed-in account's items, cached so they still apply while offline.</summary>
internal static partial class CosmeticInventory
{
    private static string Path => ArchiveEndpoint.ClientStorageSuffix is { } environment
        ? $"data/cfg/inventory-{environment}.json"
        : "data/cfg/inventory.json";

    private static string? _username;
    private static string _json = "";
    private static CancellationTokenSource? _watch;
    private static long _nextCheck;
    private static int _revision;
    private static bool _acknowledging;
    private static readonly HashSet<int> AcknowledgedThisVisit = [];
    private static int _lastApplied;
    private static int _requestId;
    internal static readonly SignalsDotnet.Signal<int> PendingCount = new(0);

    internal static void Update(AccountManager account)
    {
        if (!account.LoggedIn || _watch != null || _acknowledging || System.Environment.TickCount64 < _nextCheck)
            return;

        _watch = new CancellationTokenSource();
        _ = WatchAsync(account, _watch);
    }

    private static async Task WatchAsync(AccountManager account, CancellationTokenSource watch)
    {
        var token = account.ActiveAccount?.Token;

        try
        {
            var refresh = Current == null;
            var delay = 250;

            if (!refresh)
            {
                try
                {
                    refresh = await account.WaitForInventoryAsync(PendingCount.Value, watch.Token);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    refresh = true;
                    delay = 30000;
                }

                await LoadingWork.NextFrame;
            }

            if (watch.IsCancellationRequested || account.ActiveAccount?.Token != token || _acknowledging)
                return;

            if (refresh && await RefreshAsync(account) != null)
                delay = 30000;
            if (_watch == watch)
                _nextCheck = System.Environment.TickCount64 + delay;
        }
        finally
        {
            if (_watch == watch)
                _watch = null;
            watch.Dispose();
        }
    }

    /// <summary>Null while signed out or before the first fetch.</summary>
    public static InventoryResponse? Current
    {
        get;
        private set
        {
            field = value;
            PendingCount.Value = value?.Owned?.Count(item => item.New) ?? 0;
        }
    }

#if DEBUG
    public static IReadOnlyList<CosmeticItem> Items => _everything ?? Current?.Items ?? [];
#else
    public static IReadOnlyList<CosmeticItem> Items => Current?.Items ?? [];
#endif

    /// <summary>Raised on the game thread.</summary>
    public static event Action? Changed;

    /// <summary>What a car may wear of its saved cosmetics.</summary>
    public static CarCosmetics Restrict(string carId, CarCosmetics saved)
        => CosmeticEntitlements.Restrict(saved, carId, Items);

    /// <summary>Follows the session: the cache belongs to whoever was signed in when it was written.</summary>
    public static void Use(Account? account)
    {
        if (account?.Username == _username)
            return;

        var startup = _username is null;
        var signedOut = account is null;
        _watch?.Cancel();
        _watch = null;
        _nextCheck = 0;
        _revision++;
        _acknowledging = false;
        AcknowledgedThisVisit.Clear();
        _username = account?.Username;
#if DEBUG
        _everything = null;
#endif

        if (startup && !signedOut)
            Load();
        else
        {
            Current = null;
            Write("");
        }

        _ = NotifyAsync();
    }

    /// <summary>Returns an error message, or null when the inventory is current.</summary>
    public static Task<string?> RefreshAsync(AccountManager account)
        => FetchAsync(account, account.GetInventoryAsync);

    public static async Task<string?> BuyAsync(AccountManager account, int itemId)
    {
        var error = await FetchAsync(account, ct => account.BuyItemAsync(itemId, ct));

        if (error is null)
            GameSparker.UiRenderer?.Notifications.PlayUnlockSound();

        return error;
    }

    private static async Task<string?> FetchAsync(
        AccountManager account,
        Func<CancellationToken, Task<InventoryResponse>> fetch
    )
    {
        var token = account.ActiveAccount?.Token;

        if (token is null)
            return "Sign in to see your items.";

        try
        {
            var revision = _revision;
            var request = ++_requestId;
            var inventory = await fetch(CancellationToken.None);
            await LoadingWork.NextFrame;

            if (account.ActiveAccount?.Token != token)
                return null;

            if (revision != _revision || _acknowledging || request < _lastApplied)
                return null;
            _lastApplied = request;

            var json = JsonSerializer.Serialize(inventory, InventoryJsonContext.Default.InventoryResponse);

            if (json == _json)
                return null;

            var previous = Current;
            Current = inventory;
            Write(json);
            Changed?.Invoke();
            Announce(previous, inventory);

            return null;
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            Logging.Warning($"Could not reach the inventory: {ex.Message}");

            return ex.Message;
        }
    }

    internal static void EndGarageVisit() => AcknowledgedThisVisit.Clear();

    public static bool IsNew(int itemId)
        => AcknowledgedThisVisit.Contains(itemId)
           || Current?.Owned is { } owned
           && Array.Exists(owned, item => item.New && item.Id == itemId);

    internal static async Task MarkSeenAsync(AccountManager account, int[] ids)
    {
        if (Current is not { Owned: { } owned } inventory || !account.LoggedIn || _acknowledging)
            return;

        var token = account.ActiveAccount?.Token;
        var seen = ids.ToHashSet();
        AcknowledgedThisVisit.UnionWith(seen);
        _acknowledging = true;
        var revision = ++_revision;
        Current = inventory with
        {
            Owned = Array.ConvertAll(owned, item => seen.Contains(item.Id) ? item with { New = false } : item)
        };
        Write(JsonSerializer.Serialize(Current, InventoryJsonContext.Default.InventoryResponse));
        Changed?.Invoke();

        var failed = false;

        try
        {
            await account.MarkItemsSeenAsync(ids, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            failed = true;
            Logging.Warning($"Could not mark items as seen: {ex.Message}");
        }

        await LoadingWork.NextFrame;

        if (revision != _revision)
            return;

        _acknowledging = false;
        _revision++;

        if (failed || account.ActiveAccount?.Token != token)
        {
            Current = inventory;
            Write(JsonSerializer.Serialize(inventory, InventoryJsonContext.Default.InventoryResponse));
            Changed?.Invoke();
        }

        await RefreshAsync(account);
    }

    private static bool _checking;

    /// <summary>
    /// Looks for rewards of a race that just ended. The lobby reports it to the archive around the same
    /// time, so a second look follows.
    /// </summary>
    public static async Task CheckAfterRaceAsync(AccountManager account)
    {
        if (_checking || !account.LoggedIn)
            return;

        _checking = true;

        try
        {
            foreach (var seconds in new[] { 4, 11 })
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                await LoadingWork.NextFrame;
                await RefreshAsync(account);
            }
        }
        finally
        {
            _checking = false;
        }
    }

    private static readonly object NoticeOwner = new();

    private static void Announce(InventoryResponse? previous, InventoryResponse current)
    {
        foreach (var notice in InventoryRewards.Between(previous, current))
            Show(notice);
    }

    internal static void Show(InventoryNotice notice)
    {
        if (GameSparker.UiRenderer?.Notifications is not { } notifications)
            return;

        if (notice.IsNew)
        {
            notifications.PlayUnlockSound();
            notifications.Show(NoticeOwner, notice.Item == null ? notice.Title : "You got 1 new item!", "");

            return;
        }

        if (notice.Item is not { } item)
        {
            notifications.Show(NoticeOwner, notice.Title, notice.Message);

            return;
        }

        CarThumbnails.RequestForNotice(item);
        notifications.Show(
            NoticeOwner,
            notice.Title,
            notice.Message,
            accent: UI.Routes.GarageView.RarityColor(item),
            picture: () => UI.Routes.GarageView.ItemPicture(item)
        );
    }

    private static async Task NotifyAsync()
    {
        if (Changed is null)
            return;

        await LoadingWork.NextFrame;
        Changed?.Invoke();
    }

    private static void Load()
    {
        try
        {
            if (!TheVFS.VFS.FileExists(Path))
                return;

            var json = TheVFS.VFS.ReadAllText(Path);

            if (json.Length == 0)
                return;

            Current = JsonSerializer.Deserialize(json, InventoryJsonContext.Default.InventoryResponse);
            _json = json;
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not load the cached inventory: {ex.Message}");
        }
    }

    // The VFS has no delete, so a blank file means no cache.
    private static void Write(string json)
    {
        _json = json;

        try
        {
            using var stream = TheVFS.VFS.OpenWrite(Path);
            using var writer = new StreamWriter(stream);
            writer.Write(json);
        }
        catch (Exception ex)
        {
            Logging.Warning($"Could not cache the inventory: {ex.Message}");
        }
    }
}
