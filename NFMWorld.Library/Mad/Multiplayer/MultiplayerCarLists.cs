using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// One published archive list of cars. <see cref="Cars"/> holds canonical
/// shipped and archive car identities in the curator's order.
/// </summary>
public sealed record MultiplayerCarList(
    string PublicId,
    string Name,
    IReadOnlyList<string> Cars,
    IReadOnlyDictionary<string, string>? StockAliases = null
)
{
    public string RestrictionId => MultiplayerCarLists.RestrictionId(PublicId);
}

/// <summary>
/// The public archive lists this process knows about, shared by the lobby UI, the lobby server and
/// the game master. A game refers to a list as <c>list:&lt;publicId&gt;</c>; the immutable id is
/// what survives a rename.
/// </summary>
/// <remarks>
/// A restriction that names a list the process does not know is refused rather than treated as
/// "all cars": the fallback would silently widen a curated pool.
/// </remarks>
public static class MultiplayerCarLists
{
    public const string RestrictionPrefix = "list:";

    /// <summary>How long a fetched snapshot is trusted before another request is made.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(2);

    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    // Copy-on-write so readers never see a half-built snapshot.
    private static volatile IReadOnlyDictionary<string, MultiplayerCarList> _lists =
        new Dictionary<string, MultiplayerCarList>(StringComparer.Ordinal);

    // One restriction instance per list in the current snapshot. Find is called per frame by the
    // garage and picker, so rebuilding a set each time is both wasteful and breaks identity
    // comparisons (a record holding a HashSet compares the set by reference).
    private static volatile IReadOnlyDictionary<string, MultiplayerCarRestriction> _restrictions =
        new Dictionary<string, MultiplayerCarRestriction>(StringComparer.Ordinal);

    private static long _fetchedAtTicks = DateTimeOffset.MinValue.UtcTicks;

    public static IReadOnlyList<MultiplayerCarList> All =>
    [
        .. _lists.Values.OrderBy(list => list.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(list => list.PublicId, StringComparer.Ordinal)
    ];

    public static MultiplayerCarList? Find(string? publicId) =>
        publicId is not null && _lists.TryGetValue(publicId, out var list) ? list : null;

    /// <summary>The shared restriction for a list, or null when the snapshot does not hold it.</summary>
    public static MultiplayerCarRestriction? FindRestriction(string? publicId) =>
        publicId is not null && _restrictions.TryGetValue(publicId, out var restriction) ? restriction : null;

    public static string RestrictionId(string publicId) => RestrictionPrefix + publicId;

    public static bool IsStale =>
        DateTimeOffset.UtcNow.UtcTicks - Interlocked.Read(ref _fetchedAtTicks) > RefreshInterval.Ticks;

    /// <summary>Replaces the snapshot. Public for tests and for a caller that already fetched it.</summary>
    public static void Replace(IEnumerable<MultiplayerCarList> lists)
    {
        var snapshot = lists
            .Where(list => list.PublicId.Length > 0)
            .GroupBy(list => list.PublicId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        _lists = snapshot;
        _restrictions = snapshot.ToDictionary(
            pair => pair.Key,
            pair => new MultiplayerCarRestriction(
                RestrictionId(pair.Value.PublicId),
                pair.Value.Name,
                Cars: new HashSet<string>(pair.Value.Cars, StringComparer.Ordinal),
                StockAliases: pair.Value.StockAliases
            ),
            StringComparer.Ordinal
        );
        Interlocked.Exchange(ref _fetchedAtTicks, DateTimeOffset.UtcNow.UtcTicks);
    }

    /// <summary>
    /// Fetches the published car lists when the snapshot is stale. Returns true when the snapshot
    /// was replaced. Concurrent callers share one request.
    /// </summary>
    public static async Task<bool> RefreshAsync(ArchiveContentClient client, CancellationToken ct, bool force = false)
    {
        if (!force && !IsStale)
            return false;

        await RefreshGate.WaitAsync(ct);

        try
        {
            if (!force && !IsStale)
                return false;

            var remote = await client.ListsAsync("Car", includeMembers: true, ct);

            Replace(remote.Select(ResolveList));

            return true;
        }
        finally
        {
            RefreshGate.Release();
        }
    }

    public static string? MemberIdentity(string hash, string? stockGameId)
    {
        if (stockGameId is not null)
            return MultiplayerContentPolicy.IsStockCar(stockGameId) ? stockGameId : null;

        return ContentHashes.IsCanonical(hash) ? RadpackReader.ArchivePrefix + hash.ToLowerInvariant() : null;
    }

    internal static MultiplayerCarList ResolveList(RemoteAssetList list)
    {
        var cars = new List<string>();
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var members = list.Members ?? list.ContentHashes.Select(hash => new ArchiveListReference(hash, null));

        foreach (var member in members)
        {
            if (MemberIdentity(member.ContentHash, member.StockGameId) is not { } identity)
                continue;

            cars.Add(identity);
            if (member.StockGameId is not null && MemberIdentity(member.ContentHash, null) is { } alias)
                aliases[alias] = identity;
        }

        foreach (var car in cars)
            aliases.Remove(car);

        return new MultiplayerCarList(list.PublicId, list.Name, cars, aliases);
    }
}
