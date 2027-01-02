using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using NFMWorld.PhysicsFS;
using NFMWorldLibrary.Navigation;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Content;

/// <summary>Display metadata for a public archive asset.</summary>
public sealed record RemoteAsset(
    int Id,
    string Name,
    string Type,
    string ContentHash,
    long SizeBytes,
    string? Description,
    string? Author,
    bool Eligible,
    bool AuthorVerified = false,
    IReadOnlyList<string>? Tags = null,
    string? StockGameId = null,
    int? LapCount = null,
    bool DisableSpecialStageProperties = false
)
{
    public string? AuthorByline => string.IsNullOrWhiteSpace(Author) ? null : AuthorVerified ? $"{Author} ✓" : Author;
}

public sealed record RemoteAssetPage(IReadOnlyList<RemoteAsset> Items, int? NextCursor);

/// <summary>A null lap count uses the stage default. Special properties include stage physics and aerial mode.</summary>
public sealed record ArchiveListReference(
    string ContentHash,
    string? StockGameId,
    int? LapCount = null,
    bool DisableSpecialStageProperties = false
);

/// <summary>
/// One public content list. <see cref="ContentHashes"/> is empty unless the request asked for
/// members, which is what the car-pool registry needs and the website does not.
/// </summary>
public sealed record RemoteAssetList(
    string PublicId,
    string Name,
    string? Description,
    string? Kind,
    int Count,
    IReadOnlyList<string> ContentHashes,
    IReadOnlyList<ArchiveListReference>? Members = null
);

public sealed record ContentPrepareResult(bool Ok, string? Error)
{
    public static ContentPrepareResult Success { get; } = new(true, null);
    public static ContentPrepareResult Failure(string error) => new(false, error);
}

/// <summary>
/// The game's read-only client for public archive content: search, metadata and download.
/// </summary>
/// <remarks>
/// This deliberately does not carry the HMAC result-signing key or the lobby's server key; those
/// belong to trusted servers, not to a client that renders a list. A signed-in upload uses
/// <c>AccountManager</c>'s bearer session through its own client.
/// </remarks>
public sealed class ArchiveContentClient(string baseUrl, HttpClient? http = null) : IDisposable
{
    private readonly Uri _baseUri = new(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    private readonly bool _ownsHttp = http is null;

    public async Task<RemoteAssetPage> SearchAsync(
        string? query,
        string? type,
        int limit,
        int? after,
        CancellationToken ct
    )
    {
        const int maxPageSize = 100;
        var pageSize = Math.Clamp(limit, 1, maxPageSize);
        var creator = ArchiveUsername.FromSearchQuery(query);
        var (page, creatorFiltered) = await SearchPageAsync(creator is null ? query : null, creator, type, pageSize, after, ct);

        if (creator is null || creatorFiltered)
            return page;

        // Older archives ignore the author parameter. Filter their pages in archive order.
        var normalizedCreator = ArchiveUsername.Normalize(creator);
        var matches = new List<RemoteAsset>(pageSize);

        while (true)
        {
            for (var index = 0; index < page.Items.Count; index++)
            {
                var asset = page.Items[index];

                if (!ArchiveUsername.Matches(asset.Author, normalizedCreator))
                    continue;

                matches.Add(asset);

                if (matches.Count == pageSize)
                    return new RemoteAssetPage(matches, index + 1 < page.Items.Count ? asset.Id : page.NextCursor);
            }

            if (page.NextCursor is not { } cursor || (after is { } previous && cursor >= previous))
                return new RemoteAssetPage(matches, null);

            after = cursor;
            (page, _) = await SearchPageAsync(null, creator, type, maxPageSize, after, ct);
        }
    }

    private async Task<(RemoteAssetPage Page, bool CreatorFiltered)> SearchPageAsync(
        string? query,
        string? creator,
        string? type,
        int limit,
        int? after,
        CancellationToken ct
    )
    {
        var url = $"assets/search?limit={limit}";
        if (!string.IsNullOrWhiteSpace(query))
            url += "&query=" + Uri.EscapeDataString(query.Trim());
        if (creator is not null)
            url += "&author=" + Uri.EscapeDataString(creator);
        if (!string.IsNullOrWhiteSpace(type))
            url += "&type=" + Uri.EscapeDataString(type.Trim());
        if (after is { } cursor)
            url += "&after=" + cursor;

        using var response = await _http.GetAsync(new Uri(_baseUri, url), ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var items = new List<RemoteAsset>();

        foreach (var item in body.GetProperty("items").EnumerateArray())
        {
            items.Add(
                new RemoteAsset(
                    item.GetProperty("id").GetInt32(),
                    item.GetProperty("name").GetString() ?? "",
                    item.GetProperty("type").GetString() ?? "",
                    item.GetProperty("contentHash").GetString() ?? "",
                    item.GetProperty("sizeBytes").GetInt64(),
                    item.TryGetProperty("description", out var description) ? description.GetString() : null,
                    item.TryGetProperty("author", out var author) ? author.GetString() : null,
                    item.TryGetProperty("eligible", out var eligible) && eligible.GetBoolean(),
                    item.TryGetProperty("authorVerified", out var verified) && verified.ValueKind == JsonValueKind.True,
                    ReadTags(item)
                )
            );
        }

        int? next = body.TryGetProperty("nextCursor", out var nextCursor) && nextCursor.ValueKind == JsonValueKind.Number
            ? nextCursor.GetInt32()
            : null;

        var creatorFiltered = body.TryGetProperty("creatorFiltered", out var filtered)
                              && filtered.ValueKind
                              == JsonValueKind
            .True;

        return (new RemoteAssetPage(items, next), creatorFiltered);
    }

    /// <summary>
    /// Public content lists, optionally with their member hashes. The game asks for
    /// <c>Car</c> lists with members and turns them into car-pool restrictions.
    /// </summary>
    public async Task<IReadOnlyList<RemoteAssetList>> ListsAsync(
        string? kind,
        bool includeMembers,
        CancellationToken ct
    )
    {
        var url = "api/lists?include=" + (includeMembers ? "true" : "false");

        if (!string.IsNullOrWhiteSpace(kind))
            url += "&kind=" + Uri.EscapeDataString(kind.Trim());

        using var response = await _http.GetAsync(new Uri(_baseUri, url), ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var items = new List<RemoteAssetList>();

        foreach (var item in body.GetProperty("items").EnumerateArray())
        {
            var hashes = item.TryGetProperty("contentHashes", out var contentHashes)
                         && contentHashes.ValueKind == JsonValueKind.Array
                ? contentHashes.EnumerateArray()
                    .Select(hash => hash.GetString() ?? "")
                    .Where(hash => hash.Length > 0)
                    .ToArray()
                : Array.Empty<string>();

            items.Add(
                new RemoteAssetList(
                    item.GetProperty("publicId").GetString() ?? "",
                    item.GetProperty("name").GetString() ?? "",
                    item.TryGetProperty("description", out var description)
                    && description.ValueKind == JsonValueKind.String
                        ? description.GetString()
                        : null,
                    item.TryGetProperty("kind", out var kindName) && kindName.ValueKind == JsonValueKind.String
                        ? kindName.GetString()
                        : null,
                    item.TryGetProperty("count", out var count) ? count.GetInt32() : 0,
                    hashes,
                    item.TryGetProperty("members", out var members) && members.ValueKind == JsonValueKind.Array
                        ? members.EnumerateArray().Select(ReadListReference).ToArray()
                        : null
                )
            );
        }

        return items;
    }

    /// <summary>One published list's publicly visible members, in curated order.</summary>
    public async Task<IReadOnlyList<RemoteAsset>> ListAssetsAsync(string publicId, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            new Uri(_baseUri, "api/lists/" + Uri.EscapeDataString(publicId)),
            ct
        );

        if (response.StatusCode == HttpStatusCode.NotFound)
            return [];

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var items = new List<RemoteAsset>();

        foreach (var item in body.GetProperty("items").EnumerateArray())
        {
            var member = ReadListReference(item);
            items.Add(
                new RemoteAsset(
                    item.GetProperty("id").GetInt32(),
                    item.GetProperty("name").GetString() ?? "",
                    item.GetProperty("type").GetString() ?? "",
                    member.ContentHash,
                    item.TryGetProperty("sizeBytes", out var size) ? size.GetInt64() : 0,
                    item.TryGetProperty("description", out var description)
                                                                                       && description.ValueKind
                                                                                       == JsonValueKind
                        .String
                            ? description.GetString()
                        : null,
                    item.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.String
                        ? author.GetString()
                        : null,
                    true,
                    StockGameId: member.StockGameId,
                    LapCount: member.LapCount,
                    DisableSpecialStageProperties: member.DisableSpecialStageProperties
                )
            );
        }

        return items;
    }

    private static ArchiveListReference ReadListReference(JsonElement member)
        => new(
            member.GetProperty("contentHash").GetString() ?? "",
            member.TryGetProperty("stockGameId", out var gameId) && gameId.ValueKind == JsonValueKind.String
                ? gameId.GetString() : null,
            member.TryGetProperty("lapCount", out var laps) && laps.ValueKind == JsonValueKind.Number
                ? laps.GetInt32() : null,
            member.TryGetProperty("disableSpecialStageProperties", out var disabled) && disabled.ValueKind == JsonValueKind.True
        );

    /// <summary>Metadata for one public asset, used to decide eligibility before downloading.</summary>
    public async Task<RemoteAsset?> MetadataAsync(string hash, CancellationToken ct)
    {
        if (!ContentHashes.IsCanonical(hash))
            return null;

        using var response = await _http.GetAsync(new Uri(_baseUri, $"assets/meta/{hash.ToLowerInvariant()}"), ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        var item = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

        return new RemoteAsset(
            item.GetProperty("id").GetInt32(),
            item.GetProperty("name").GetString() ?? "",
            item.GetProperty("type").GetString() ?? "",
            item.GetProperty("contentHash").GetString() ?? "",
            item.GetProperty("sizeBytes").GetInt64(),
            item.TryGetProperty("description", out var description) ? description.GetString() : null,
            item.TryGetProperty("author", out var author) ? author.GetString() : null,
            item.TryGetProperty("eligible", out var eligible) && eligible.GetBoolean(),
            item.TryGetProperty("authorVerified", out var verified) && verified.ValueKind == JsonValueKind.True,
            ReadTags(item)
        );
    }

    private static string[] ReadTags(JsonElement item)
        => item.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array
            ? tags.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String)
                .Select(tag => tag.GetString()!).ToArray()
            : [];

    /// <summary>
    /// Downloads one asset, refusing more than <paramref name="maxBytes"/> and anything whose
    /// bytes do not hash to <paramref name="hash"/>.
    /// </summary>
    public async Task<byte[]> DownloadAsync(string hash, int maxBytes, CancellationToken ct, bool forThumbnail = false)
    {
        if (!ContentHashes.IsCanonical(hash))
            throw new InvalidDataException("Not a content hash.");

        var normalized = hash.ToLowerInvariant();
        using var response = await _http.GetAsync(
            new Uri(_baseUri, forThumbnail ? $"assets/{normalized}/thumbnail-source" : $"assets/{normalized}"),
            HttpCompletionOption.ResponseHeadersRead,
            ct
        );
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } length && length > maxBytes + RadpackCipher.Overhead)
            throw new InvalidDataException($"Asset is larger than {maxBytes} bytes.");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes + RadpackCipher.Overhead)
                throw new InvalidDataException($"Asset is larger than {maxBytes} bytes.");
            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        var actual = ContentHashes.OfAsset(RadpackCipher.Plain(bytes));

        if (!string.Equals(actual, normalized, StringComparison.Ordinal))
            throw new InvalidDataException("The downloaded asset's hash does not match the requested one.");

        return bytes;
    }

    /// <summary>The bot navigation the archive baked for a stage, or null when it has none for this build.</summary>
    public async Task<byte[]?> DownloadNavigationAsync(string hash, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            new Uri(_baseUri, $"assets/{ContentHashes.Normalize(hash)}/navigation/{StockNavigation.Version}"),
            HttpCompletionOption.ResponseHeadersRead,
            ct
        );

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(StockNavigation.MaxFileBytes, ct);

        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}

/// <summary>One replay published to the archive, as the browser lists it.</summary>
public sealed record RemoteReplay(
    int Id,
    string Username,
    string StageName,
    string CarName,
    string StageKey,
    string CarKey,
    int TotalTicks,
    int ReplayVersion,
    DateTimeOffset? CreatedAt = null
);

public sealed record RemoteReplayPage(IReadOnlyList<RemoteReplay> Items, int? NextCursor);

/// <summary>One ranked time on a stage/car board.</summary>
public sealed record RemoteLeaderboardEntry(
    int Id,
    string Username,
    int TotalTicks,
    int ReplayVersion,
    DateTimeOffset? CreatedAt = null
);

/// <summary>
/// Read-only client for the archive's public replay list and downloads.
/// </summary>
/// <remarks>
/// Separate from <see cref="ArchiveContentClient"/> because the endpoints and shapes differ; both
/// point at the same archive. A downloaded replay is verified by parsing it, since the archive
/// stores recordings outside the content-addressed asset store and cannot be checked by hash.
/// </remarks>
public sealed class ArchiveReplayClient(string baseUrl, HttpClient? http = null) : IDisposable
{
    private readonly Uri _baseUri = new(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    private readonly bool _ownsHttp = http is null;

    /// <summary>
    /// The ranked times for one stage and car gameplay key, fastest first. Outdated replay
    /// versions are excluded by the archive, so every row can be raced as a ghost. A refusal that
    /// carries an <c>error</c> message (an out-of-date game) surfaces that message.
    /// </summary>
    public async Task<IReadOnlyList<RemoteLeaderboardEntry>> LeaderboardAsync(
        string stageKey,
        string carKey,
        int limit,
        CancellationToken ct
    )
    {
        var url = $"tt/leaderboard?stageKey={Uri.EscapeDataString(stageKey)}"
                  + $"&carKey={Uri.EscapeDataString(carKey)}&limit={Math.Clamp(limit, 1, 100)}";

        using var response = await _http.GetAsync(new Uri(_baseUri, url), ct);

        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.BadRequest && await ReadErrorMessageAsync(response, ct) is { } message)
                throw new HttpRequestException(message, null, response.StatusCode);

            response.EnsureSuccessStatusCode();
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        var items = new List<RemoteLeaderboardEntry>();

        foreach (var item in document.RootElement.EnumerateArray())
        {
            items.Add(
                new RemoteLeaderboardEntry(
                    item.GetProperty("id").GetInt32(),
                    item.GetProperty("username").GetString() ?? "",
                    item.GetProperty("totalTicks").GetInt32(),
                    item.GetProperty("replayVersion").GetInt32(),
                    item.TryGetProperty("createdAt", out var createdAt)
                    && createdAt.ValueKind == JsonValueKind.String
                    && createdAt.TryGetDateTimeOffset(out var date)
                        ? date : null
                )
            );
        }

        return items;
    }

    private static async Task<string?> ReadErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);

            return body.ValueKind == JsonValueKind.Object
                   && body.TryGetProperty("error", out var error)
                   && error.ValueKind == JsonValueKind.String
                   && !string.IsNullOrWhiteSpace(error.GetString())
                ? error.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<RemoteReplayPage> BrowseAsync(string? query, int limit, int? after, CancellationToken ct)
    {
        var url = $"tt/replays?limit={Math.Clamp(limit, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(query))
            url += "&query=" + Uri.EscapeDataString(query.Trim());
        if (after is { } cursor)
            url += "&after=" + cursor;

        using var response = await _http.GetAsync(new Uri(_baseUri, url), ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var items = new List<RemoteReplay>();

        foreach (var item in body.GetProperty("items").EnumerateArray())
        {
            items.Add(
                new RemoteReplay(
                    item.GetProperty("id").GetInt32(),
                    item.GetProperty("username").GetString() ?? "",
                    item.GetProperty("stageName").GetString() ?? "",
                    item.GetProperty("carName").GetString() ?? "",
                    item.GetProperty("stageKey").GetString() ?? "",
                    item.GetProperty("carKey").GetString() ?? "",
                    item.GetProperty("totalTicks").GetInt32(),
                    item.GetProperty("replayVersion").GetInt32(),
                    item.TryGetProperty("createdAt", out var createdAt)
                    && createdAt.ValueKind == JsonValueKind.String
                    && createdAt.TryGetDateTimeOffset(out var date)
                        ? date : null
                )
            );
        }

        int? next = body.TryGetProperty("nextCursor", out var nextCursor) && nextCursor.ValueKind == JsonValueKind.Number
            ? nextCursor.GetInt32()
            : null;

        return new RemoteReplayPage(items, next);
    }

    /// <summary>Fetches one replay's bytes, bounded so a hostile response cannot exhaust memory.</summary>
    public async Task<byte[]> DownloadAsync(int id, int maxBytes, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            new Uri(_baseUri, $"tt/replay/{id}"),
            HttpCompletionOption.ResponseHeadersRead,
            ct
        );
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
            throw new InvalidDataException($"Replay is larger than {maxBytes} bytes.");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new InvalidDataException($"Replay is larger than {maxBytes} bytes.");
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}

public static class ContentHashes
{
    public static bool IsCanonical(string? hash)
        => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    /// <summary>
    /// The bare hash behind either a hash or a canonical <c>archive/&lt;sha256&gt;</c> reference.
    /// Both forms reach the cache: search results and the wire carry references, while the
    /// archive's own endpoints are keyed by hash.
    /// </summary>
    public static bool TryResolve(string? reference, out string hash)
    {
        hash = "";
        var trimmed = reference?.Trim();

        if (string.IsNullOrEmpty(trimmed))
            return false;

        var candidate = RadpackReader.IsArchiveId(trimmed)
            ? trimmed[RadpackReader.ArchivePrefix.Length..]
            : trimmed;

        if (!IsCanonical(candidate))
            return false;

        hash = candidate.ToLowerInvariant();

        return true;
    }

    public static string Normalize(string hash)
        => hash.Trim().ToLowerInvariant();

    public static string Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>
    /// The identity of an unencrypted asset file. A zstd radpack is hashed unpacked, so that neither the
    /// compressor's version nor its level is part of it; everything else is hashed as it is.
    /// </summary>
    /// <exception cref="InvalidDataException">A zstd radpack is damaged.</exception>
    public static string OfAsset(ReadOnlySpan<byte> bytes)
        => RadpackSerializer.IsZstd(bytes) ? RadpackSerializer.HashUnpacked(bytes) : Of(bytes);
}

/// <summary>
/// Prepared archive content, mounted at the canonical <c>archive/&lt;sha256&gt;</c> paths.
/// </summary>
/// <remarks>
/// A file only appears here after its bytes have verified against the requested hash and decoded
/// as the expected kind, so a synchronous loader can read it without a network call and never sees
/// a partial or corrupt copy. Desktop keeps the cache on disk across restarts; the browser's write
/// root is MEMFS, so there it lasts for the session.
/// </remarks>
public static class ContentCache
{
    private static readonly SemaphoreSlim[] Gates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];
    private static string? _root;
    private static ArchiveCacheFileSystem? _mounted;

    /// <summary>The cache directory, or null before <see cref="Mount"/>.</summary>
    public static string? Root => _root;

    /// <summary>Mounts the cache so cached assets win over the network mount. Idempotent.</summary>
    /// <remarks>
    /// Desktop keeps the cache in the player's local app data rather than the game folder: the
    /// working directory differs between launch methods, and an install folder may not be writable,
    /// so a cache there repeats every download after a restart. The browser's write root is MEMFS,
    /// so there it still lasts only for the session.
    /// </remarks>
    public static void Mount()
    {
        if (_mounted is not null)
            return;

        foreach (var root in CacheRoots())
        {
            try
            {
                MountAt(root);
                Logging.Info($"[Cache] Archive cache: {_root}");

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logging.Warning($"[Cache] Archive cache '{root}' is not writable: {ex.Message}");
            }
        }

        Logging.Warning("[Cache] No writable archive cache; downloads will not persist.");
    }

    /// <summary>The per-user cache first, then the session's write root.</summary>
    internal static IEnumerable<string> CacheRoots()
    {
        if (OperatingSystem.IsBrowser())
        {
            if (TheVFS.VFS.WriteRoot is { } browserRoot)

                yield return Path.Combine(browserRoot, "cache", "archive");

            yield break;
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (!string.IsNullOrWhiteSpace(local))

            yield return Path.Combine(local, "NFMWorld", "cache", "archive");

        // Read-only profiles and sandboxes still get a cache for this install.

        if (TheVFS.VFS.WriteRoot is { } writeRoot)

            yield return Path.Combine(writeRoot, "data", "cache", "archive");
    }

    /// <summary>Mounts the cache at an explicit root; used by tests and alternative heads.</summary>
    public static void MountAt(string root)
    {
        if (_mounted is not null)
            return;

        Directory.CreateDirectory(root);
        var full = Path.GetFullPath(root);
        var mounted = new ArchiveCacheFileSystem(full);
        TheVFS.VFS.Mount(mounted);
        _root = full;
        _mounted = mounted;
    }

    /// <summary>Whether a canonical asset is already in the cache. Takes a hash or an <c>archive/</c> id.</summary>
    public static bool IsPrepared(string reference)
        => _root is not null
           && ContentHashes.TryResolve(reference, out var hash)
           && File.Exists(PathFor(hash));

    /// <summary>The VFS path a prepared asset is read from.</summary>
    public static string PathForHash(string reference)
        => RadpackReader.ArchivePrefix
           + (ContentHashes.TryResolve(reference, out var hash) ? hash : ContentHashes.Normalize(reference));

    /// <summary>
    /// Downloads and prepares one asset for the given kind, coalescing concurrent requests for the
    /// same hash. Cancellation belongs to the caller: a cancelled waiter does not cancel the work
    /// another caller is waiting on.
    /// </summary>
    public static async Task<ContentPrepareResult> PrepareAsync(
        ArchiveContentClient client,
        string reference,
        AssetKind kind,
        CancellationToken ct
    )
    {
        if (_root is null)
            return ContentPrepareResult.Failure("The content cache is not mounted.");

        if (!ContentHashes.TryResolve(reference, out var normalized))
            return ContentPrepareResult.Failure("Not a content hash.");

        var radpackKind = AssetKinds.ToRadpackType(kind);

        if (radpackKind is null)
            return ContentPrepareResult.Failure($"{AssetKinds.Name((byte)kind)} is not downloadable content.");

        if ((await ReadPreparedAsync(normalized, radpackKind.Value, ct)).Ok)
            return ContentPrepareResult.Success;

        var gate = Gates[byte.Parse(
            normalized.AsSpan(0, 2),
            System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture
        )
                   % Gates.Length];
        await gate.WaitAsync(ct);

        try
        {
            if ((await ReadPreparedAsync(normalized, radpackKind.Value, ct)).Ok)
                return ContentPrepareResult.Success;

            byte[] bytes;

            try
            {
                bytes = await client.DownloadAsync(normalized, RadpackLimits.MaxCompressedBytes, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
            {
                return ContentPrepareResult.Failure($"Could not download the asset: {ex.Message}");
            }

            if (!TryDecode(bytes, normalized, radpackKind.Value, out var error))
                return ContentPrepareResult.Failure(error!);

            try
            {
                await PublishAsync(PathFor(normalized), bytes, ct);
            }
            catch (IOException ex)
            {
                return ContentPrepareResult.Failure($"Could not cache the asset: {ex.Message}");
            }

            return ContentPrepareResult.Success;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Fetches the archive's baked navigation for a published stage. Best effort: without it the game
    /// builds the navigation itself, so a slow or missing archive only costs the timeout.
    /// </summary>
    public static async Task PrepareNavigationAsync(ArchiveContentClient client, string stage)
    {
        if (_root is null || !RadpackReader.IsArchiveId(stage) || !ContentHashes.TryResolve(stage, out var hash))
            return;

        if (ReadNavigation(stage) is { } cached && StockNavigation.IsUsable(cached, hash))
            return;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            if (await client.DownloadNavigationAsync(hash, timeout.Token) is not { } file
                || !StockNavigation.IsUsable(
                    file,
                    hash
                ))
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(NavigationPathFor(hash))!);
            await PublishAsync(NavigationPathFor(hash), file, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Logging.Info($"No baked navigation for '{stage}': {ex.Message}");
        }
    }

    internal static byte[]? ReadNavigation(string stage)
    {
        if (_root is null || !ContentHashes.TryResolve(stage, out var hash))
            return null;

        try
        {
            return File.Exists(NavigationPathFor(hash)) ? File.ReadAllBytes(NavigationPathFor(hash)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string NavigationPathFor(string normalizedHash)
        => Path.Combine(_root!, "navigation", normalizedHash + StockNavigation.Extension);

    /// <summary>Removes a cached asset so the next prepare fetches it again.</summary>
    public static void Invalidate(string reference)
    {
        if (_root is null || !ContentHashes.TryResolve(reference, out var hash))
            return;

        var path = PathFor(hash);
        if (File.Exists(path))
            File.Delete(path);
    }

    /// <summary>True when <paramref name="bytes"/> are a well-formed radpack of the expected kind.</summary>
    public static bool TryDecode(byte[] bytes, string reference, RadpackType kind, out string? error)
    {
        if (!ContentHashes.TryResolve(reference, out var hash))
        {
            error = "Not a content hash.";

            return false;
        }

        try
        {
            if (!string.Equals(ContentHashes.OfAsset(RadpackCipher.Plain(bytes)), hash, StringComparison.Ordinal))
            {
                error = "The asset's hash does not match the requested one.";

                return false;
            }

            var asset = RadpackReader.Read(
                bytes,
                RadpackReader.ArchivePrefix + hash,
                kind,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            );

            // A car this build cannot drive must never reach the cache: it would be handed to the
            // race as a model and throw when the physics built its wheels. The archive refuses
            // these on upload; this is the same rule on the receiving side, for rows that predate it.

            if (kind == RadpackType.Car
                && asset is RadpackRad3d car
                && CarModelValidator.Validate(car.Rad) is { } invalid)
            {
                error = $"The car cannot be driven: {invalid}";

                return false;
            }

            if (kind == RadpackType.Skin
                && asset is RadpackRad3d skin
                && SkinModelValidator.Validate(skin.Rad) is { } skinInvalid)
            {
                error = $"The skin cannot be used: {skinInvalid}";

                return false;
            }

            error = null;

            return true;
        }
        catch (InvalidDataException ex)
        {
            error = ex.Message;

            return false;
        }
    }

    private static string PathFor(string normalizedHash) => Path.Combine(_root!, normalizedHash);

    /// <summary>
    /// Reads a prepared asset and checks it again. A file left half-written by an older build, or
    /// damaged on disk, is deleted so it is fetched and republished rather than handed to a
    /// loader that would report the whole asset as corrupt.
    /// </summary>
    private static async Task<(bool Ok, string? Error)> ReadPreparedAsync(
        string normalizedHash,
        RadpackType kind,
        CancellationToken ct
    )
    {
        var path = PathFor(normalizedHash);

        if (!File.Exists(path))
            return (false, null);

        byte[] bytes;

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, ct);
        }
        catch (IOException)
        {
            return (false, null);
        }

        if (TryDecode(bytes, normalizedHash, kind, out var error))
            return (true, error);

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }

        return (false, error);
    }

    /// <summary>
    /// Writes through a temporary file in the cache directory and renames over the final name, so
    /// a reader never observes a partially written asset.
    /// </summary>
    private static async Task PublishAsync(string destination, byte[] bytes, CancellationToken ct)
    {
        // A per-attempt name: two processes (a game and a game master under one account) can
        // download the same asset at once, and a fixed ".tmp-" name would make one of them fail.
        var temporary = $"{destination}.tmp-{Guid.NewGuid():N}";

        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true
            ))
            {
                await stream.WriteAsync(bytes, ct);
            }

            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }
}

/// <summary>
/// Serves prepared assets at <c>archive/&lt;sha256&gt;</c>. Enumeration only knows what has been
/// fetched, matching the archive mount's fetched-only semantics.
/// </summary>
internal sealed class ArchiveCacheFileSystem(string root) : IVirtualFileSystem
{
    private const string Prefix = RadpackReader.ArchivePrefix;

    public Stream? OpenRead(string path)
    {
        var file = FileFor(path);

        return file is not null ? File.OpenRead(file) : null;
    }

    public Stream? OpenWrite(string path) => null;

    public bool FileExists(string path) => FileFor(path) is not null;

    public bool DirectoryExists(string path)
        => path.Replace('\\', '/').Trim('/') is "archive" or "" && Directory.Exists(root);

    public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
    {
        var directory = path.Replace('\\', '/').Trim('/');
        while (directory.StartsWith("./", StringComparison.Ordinal))
            directory = directory[2..];
        if (directory == ".")
            directory = "";

        if (!directory.Equals("archive", StringComparison.OrdinalIgnoreCase)
            && !(directory.Length == 0 && searchOption == SearchOption.AllDirectories)
            || !Directory.Exists(root))

            yield break;

        foreach (var file in Directory.EnumerateFiles(root, "*"))
        {
            var name = Path.GetFileName(file);

            if (ContentHashes.IsCanonical(name)
                && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(searchPattern, name, ignoreCase: true))

                yield return Prefix + name.ToLowerInvariant();
        }
    }

    private string? FileFor(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];

        if (!normalized.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var hash = normalized[Prefix.Length..];

        if (!ContentHashes.IsCanonical(hash))
            return null;

        var file = Path.Combine(root, ContentHashes.Normalize(hash));

        return File.Exists(file) ? file : null;
    }
}
