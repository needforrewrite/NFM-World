using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NFMWorldLibrary.Accounts;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Accounts;

internal sealed record SavedAssetEntry(
    RemoteAsset Asset,
    string? Category,
    int? ThumbnailRevision = null,
    int Downloads = 0,
    double Stars = 0,
    string? PreviewUrl = null,
    int? SaveCount = null)
{
    public string Reference => RadpackReader.ArchivePrefix + Asset.ContentHash;
}

internal sealed record ArchiveBrowsePage(SavedAssetEntry[] Items, int Page, int Pages, int Count);

public sealed partial class AccountManager
{
    internal RequestResult OpenAssetPreview(SavedAssetEntry entry)
        => OpenBrowserPage(Uri.TryCreate(entry.PreviewUrl, UriKind.Absolute, out var preview)
                           && preview.Scheme is "http" or "https"
                               ? preview
            : new Uri(_baseUri, $"asset/{entry.Asset.Id}"));

    internal async Task<ArchiveBrowsePage> BrowseAssetsAsync(
        string query,
        string? type,
        string sort,
        string time,
        int page,
        CancellationToken ct
    )
    {
        var url = $"assets/browse?page={page}&sort={sort}&time={time}&query={Uri.EscapeDataString(query)}";
        if (type is not null)
            url += "&type=" + Uri.EscapeDataString(type);

        var body = await ReadArchiveAsync(url, ActiveAccount, ct);

        return new ArchiveBrowsePage(
            body.GetProperty("items").EnumerateArray().Select(ReadSavedEntry).ToArray(),
            body.GetProperty("page").GetInt32(),
            body.GetProperty("pages").GetInt32(),
            body.GetProperty("count").GetInt32()
        );
    }

    internal async Task<SavedAssetEntry[]> ListSavedAssetsAsync(AssetKind kind, CancellationToken ct)
    {
        if (ActiveAccount is not { } account)
            return [];

        var saved = new List<SavedAssetEntry>();
        var url = "assets/saved?type=" + AssetKinds.Name((byte)kind);
        int? cursor = null;

        do
        {
            var body = await ReadArchiveAsync(cursor is { } after ? url + "&after=" + after : url, account, ct);
            saved.AddRange(body.GetProperty("items").EnumerateArray().Select(ReadSavedEntry));
            var nextCursor = body.GetProperty("nextCursor");
            cursor = nextCursor.ValueKind == JsonValueKind.Number ? nextCursor.GetInt32() : null;
        } while (cursor is not null);

        return ActiveAccount?.Token == account.Token ? saved.ToArray() : [];
    }

    internal async Task<int?> SetSavedAssetAsync(int id, bool save, CancellationToken ct)
        => await ModifySavedAssetAsync(save ? HttpMethod.Put : HttpMethod.Delete, $"assets/saved/{id}", ct);

    internal async Task CategorizeSavedCarAsync(int id, string category, CancellationToken ct)
        => await ModifySavedAssetAsync(HttpMethod.Patch, $"assets/saved/{id}?category={Uri.EscapeDataString(category)}", ct);

    internal async Task<byte[]> GetArchiveThumbnailAsync(SavedAssetEntry entry, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            new Uri(_baseUri, $"assets/thumbnail/{entry.Asset.Id}/{entry.Asset.ContentHash}/{entry.ThumbnailRevision}.png"),
            ct
        );
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private async Task<int?> ModifySavedAssetAsync(HttpMethod method, string path, CancellationToken ct)
    {
        var account = ActiveAccount ?? throw new InvalidOperationException("Sign in to save Archive assets.");
        using var request = new HttpRequestMessage(method, new Uri(_baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        using var response = await _http.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(await ReadErrorAsync(response, assetRequest: true), null, response.StatusCode);

        return response.Headers.TryGetValues("X-Asset-Save-Count", out var counts)
               && int.TryParse(counts.FirstOrDefault(), out var count) ? count : null;
    }

    private async Task<JsonElement> ReadArchiveAsync(string path, Account? account, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri, path));
        if (account is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync(AccountJsonContext.Default.JsonElement, ct);
    }

    private static SavedAssetEntry ReadSavedEntry(JsonElement item)
    {
        var asset = item.GetProperty("asset");

        return new SavedAssetEntry(
            new RemoteAsset(
                asset.GetProperty("id").GetInt32(),
                asset.GetProperty("name").GetString() ?? "",
                asset.GetProperty("type").GetString() ?? "",
                asset.GetProperty("contentHash").GetString() ?? "",
                asset.GetProperty("sizeBytes").GetInt64(),
                asset.GetProperty("description").GetString(),
                asset.GetProperty("author").GetString(),
                asset.GetProperty("eligible").GetBoolean(),
                asset.GetProperty("authorVerified").GetBoolean(),
                asset.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString() ?? "").ToArray()
            ),
            item.GetProperty("category").GetString(),
            item.TryGetProperty("thumbnailRevision", out var revision) && revision.ValueKind == JsonValueKind.Number
                ? revision.GetInt32()
                : null,
            asset.GetProperty("downloadCount").GetInt32(),
            asset.GetProperty("stars").GetDouble(),
            item.TryGetProperty("previewUrl", out var preview) ? preview.GetString() : null,
            item.TryGetProperty("saveCount", out var saves) && saves.TryGetInt32(out var count) ? count : null
        );
    }
}
