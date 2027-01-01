using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using NFMWorldLibrary.Cosmetics;

namespace NFMWorld.Accounts;

public sealed partial class AccountManager
{
    internal Task<InventoryResponse> GetInventoryAsync(CancellationToken ct)
        => SendInventoryAsync(HttpMethod.Get, "inventory", InventoryJsonContext.Default.InventoryResponse, ct);

    internal Task<ShopResponse> GetShopAsync(CancellationToken ct)
        => SendInventoryAsync(HttpMethod.Get, "inventory/shop", InventoryJsonContext.Default.ShopResponse, ct);

    internal Task<AchievementsResponse> GetAchievementsAsync(CancellationToken ct)
        => SendInventoryAsync(
            HttpMethod.Get,
            "inventory/achievements",
            InventoryJsonContext.Default.AchievementsResponse,
            ct
        );

#if DEBUG
    internal Task<EntitlementsResponse> GetCatalogAsync(CancellationToken ct)
        => SendInventoryAsync(
            HttpMethod.Get,
            "inventory/catalog",
            InventoryJsonContext.Default.EntitlementsResponse,
            ct
        );
#endif

    internal async Task<bool> WaitForInventoryAsync(int pending, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, $"inventory/changes?pending={pending}"));
        request.Headers.Authorization = new("Bearer", ActiveAccount?.Token);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        return response.StatusCode == HttpStatusCode.OK;
    }

    internal async Task MarkItemsSeenAsync(int[] ids, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "inventory/seen"));
        request.Headers.Authorization = new("Bearer", ActiveAccount?.Token);
        request.Content = JsonContent.Create(new SeenItemsRequest(ids), InventoryJsonContext.Default.SeenItemsRequest);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    internal Task<InventoryResponse> BuyItemAsync(int itemId, CancellationToken ct)
        => SendInventoryAsync(
            HttpMethod.Post,
            $"inventory/shop/{itemId}/buy",
            InventoryJsonContext.Default.InventoryResponse,
            ct
        );

    private async Task<T> SendInventoryAsync<T>(
        HttpMethod method,
        string path,
        JsonTypeInfo<T> type,
        CancellationToken ct
    )
    {
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, path));
        request.Headers.Authorization = new("Bearer", ActiveAccount?.Token);
        using var response = await _http.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                response.StatusCode == HttpStatusCode.Conflict
                    ? "You already own that, or do not have enough points."
                    : await ReadErrorAsync(response, assetRequest: true)
            );

        return await response.Content.ReadFromJsonAsync(type, ct)
               ?? throw new HttpRequestException("The Archive returned an empty inventory.");
    }
}
