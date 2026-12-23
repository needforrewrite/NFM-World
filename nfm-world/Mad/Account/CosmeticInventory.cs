using System.Text.Json;
using NFMWorld.Gameplay;
using NFMWorld.Reactor;
using NFMWorldLibrary;
using NFMWorldLibrary.Accounts;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Util;

namespace NFMWorld.Accounts;

/// <summary>The signed-in account's items, cached so they still apply while offline.</summary>
internal static class CosmeticInventory
{
    private static string Path => ArchiveEndpoint.ClientStorageSuffix is { } environment
        ? $"data/cfg/inventory-{environment}.json"
        : "data/cfg/inventory.json";

    private static string? _username;
    private static string _json = "";

    /// <summary>Null while signed out or before the first fetch.</summary>
    public static InventoryResponse? Current { get; private set; }

    public static IReadOnlyList<CosmeticItem> Items => Current?.Items ?? [];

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

    public static Task<string?> BuyAsync(AccountManager account, int itemId)
        => FetchAsync(account, ct => account.BuyItemAsync(itemId, ct));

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

            Current = inventory;
            Write(json);
            Changed?.Invoke();

            return null;
        }
        catch (Exception ex)
        {
            await LoadingWork.NextFrame;
            Logging.Warning($"Could not reach the inventory: {ex.Message}");

            return ex.Message;
        }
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
