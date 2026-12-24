using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Accounts;

#if !NFMW_PREVIEW
internal sealed record AssetForReview(
    int Id,
    string Name,
    string Type,
    string? Owner,
    string ContentHash,
    long SizeBytes,
    bool IsReplacement);

internal sealed record AssetReviewPage(AssetForReview[] Items, int? NextCursor);

public sealed partial class AccountManager
{
    private const string ReviewPath = "moderation/asset-previews";
    internal string ReviewArchiveHost => _baseUri.Authority;

    internal async Task<AssetReviewPage> ListAssetReviewsAsync(string query, int? cursor, CancellationToken ct)
    {
        var account = ActiveAccount is { IsStaff: true } staff
            ? staff
            : throw new InvalidOperationException("Sign in with a staff account to review assets.");
        var url = $"{ReviewPath}?query={Uri.EscapeDataString(query)}";
        if (cursor is { } after)
            url += "&after=" + after;

        var body = await ReadArchiveAsync(url, account, ct);

        if (ActiveAccount?.Token != account.Token)
            throw new InvalidOperationException("The staff session changed. Reopen the review queue.");

        return new AssetReviewPage(
            body.GetProperty("items").EnumerateArray().Select(row => new AssetForReview(
                    row.GetProperty("id").GetInt32(),
                    row.GetProperty("name").GetString()!,
                    row.GetProperty("type").GetString()!,
                    row.GetProperty("owner").GetString(),
                    row.GetProperty("contentHash").GetString()!,
                    row.GetProperty("sizeBytes").GetInt64(),
                    row.GetProperty("isReplacement").GetBoolean()
                )
            ).ToArray(),
            body.GetProperty("nextCursor").ValueKind == JsonValueKind.Number
                ? body.GetProperty("nextCursor").GetInt32()
                : null
        );
    }

    internal async Task<byte[]> DownloadAssetReviewAsync(AssetForReview asset, CancellationToken ct)
    {
        if (ActiveAccount is not { IsStaff: true } account)
            throw new InvalidOperationException("Sign in with a staff account to review assets.");
        if (asset.SizeBytes is <= 0 or > RadpackLimits.MaxCompressedBytes)
            throw new InvalidDataException("This submission exceeds the preview size limit.");

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(_baseUri, $"{ReviewPath}/{asset.Id}/{Uri.EscapeDataString(asset.ContentHash)}")
        );
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("The submission is unavailable. Go back and refresh the review queue.");
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } length && length != asset.SizeBytes)
            throw new InvalidDataException("The submitted file size changed.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[(int)asset.SizeBytes];
        await stream.ReadExactlyAsync(bytes, ct);

        if (await stream.ReadAsync(new byte[1], ct) != 0)
            throw new InvalidDataException("The submitted file size changed.");
        if (ActiveAccount?.Token != account.Token)
            throw new InvalidOperationException("The staff session changed. Reopen the review queue.");

        return bytes;
    }
}
#endif
