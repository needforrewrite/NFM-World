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

    /// <summary>Null while signed out or before the first fetch.</summary>
    public static InventoryResponse? Current { get; private set; }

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
            var inventory = await fetch(CancellationToken.None);
            await LoadingWork.NextFrame;

            if (account.ActiveAccount?.Token != token)
                return null;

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

    public static bool IsNew(int itemId)
        => Current?.Owned is { } owned && Array.Exists(owned, item => item.New && item.Id == itemId);

    /// <summary>Clears the NEW marks here and on the archive. A failed request brings them back later.</summary>
    public static async Task MarkAllSeenAsync(AccountManager account)
    {
        if (Current is not { Owned: { } owned } inventory || !account.LoggedIn)
            return;

        var ids = owned.Where(item => item.New).Select(item => item.Id).ToArray();

        if (ids.Length == 0)
            return;

        Current = inventory with { Owned = Array.ConvertAll(owned, item => item with { New = false }) };
        Write(JsonSerializer.Serialize(Current, InventoryJsonContext.Default.InventoryResponse));

        try
        {
            await account.MarkItemsSeenAsync(ids, CancellationToken.None);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            Logging.Warning($"Could not mark items as seen: {ex.Message}");
        }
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

        if (notice.Item is not { } item)
        {
            notifications.Show(
                NoticeOwner,
                notice.Title,
                notice.Message,
                unlock: notice.Unlocked is { } several
                    ? new Unlock(several.ToUpperInvariant(), UI.Routes.GarageView.RarityColor(ItemRarity.UltraRare), 0)
                    : null
            );

            return;
        }

        CarThumbnails.RequestForNotice(item);
        var color = UI.Routes.GarageView.RarityColor(notice.IsAchievement ? ItemRarity.UltraRare : item.Rarity);
        notifications.Show(
            NoticeOwner,
            notice.Title,
            notice.Message,
            action: notice.IsNew
                ? new NotificationCenter.NotificationAction(
                    "CUSTOMIZE",
                    () => GameSparker.CurrentPhase.CustomizeItem?.Invoke(item),
                    () => GameSparker.CurrentPhase.CustomizeItem is not null,
                    "Wear it in the garage, under CUSTOMIZE CAR."
                )
                : null,
            accent: color,
            picture: () => UI.Routes.GarageView.ItemPicture(item),
            unlock: notice.Unlocked is { } unlocked
                ? new Unlock(
                    unlocked.ToUpperInvariant(),
                    color,
                    notice.IsAchievement ? 48 : 14 + 11 * (int)item.Rarity
                )
                : null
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
