using System.Collections.Concurrent;
using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Plugins;
using NFMWorldLibrary.Rad;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Gamemodes;

/// <summary>
/// The cars a player may keep in a gamemode that only takes certain ones, for a car picker. An archive
/// car's stats are unknown until it is downloaded, so those go through <see cref="FilterAsync"/>.
/// </summary>
public sealed class RoleCarFilter
{
    private const int Downloads = 4;

    private readonly string[] _pools;
    private readonly MultiplayerCarRestriction? _restriction;
    private readonly Func<string, CancellationToken, Task<Rad3d?>> _read;
    private readonly ConcurrentDictionary<string, bool> _known = new(StringComparer.OrdinalIgnoreCase);

    private RoleCarFilter(
        string[] pools,
        MultiplayerCarRestriction? restriction,
        Func<string, CancellationToken, Task<Rad3d?>> read
    )
    {
        _pools = pools;
        _restriction = restriction;
        _read = read;
    }

    /// <summary>
    /// Null when there is nothing to filter: some role takes any car, or the game's car restriction leaves
    /// none that suit a role.
    /// </summary>
    /// <param name="read">Downloads and reads an archive car. Runs on worker threads.</param>
    public static RoleCarFilter? Create(
        GamemodeSummary gamemode,
        MultiplayerCarRestriction? restriction,
        Func<string, CancellationToken, Task<Rad3d?>> read
    )
    {
        var pools = gamemode.CarRoles.Select(role => role.Cars).Distinct().ToArray();

        if (pools.Length == 0 || pools.Contains(GamemodeCars.Any))
            return null;

        var filter = new RoleCarFilter(pools, restriction, read);

        return filter.FromList || filter.FirstShipped() is not null ? filter : null;
    }

    /// <summary>One filter for each role that only takes certain cars. Empty when everybody has the same role.</summary>
    public static IReadOnlyList<(string Role, RoleCarFilter Filter)> ForRoles(
        GamemodeSummary gamemode,
        MultiplayerCarRestriction? restriction,
        Func<string, CancellationToken, Task<Rad3d?>> read
    )
        => gamemode.CarRoles.Count < 2
            ? []
            :
            [
                .. gamemode.CarRoles
                .Select(role => (role.Name, Filter: Create(gamemode with { CarRoles = [role] }, restriction, read)))
                .Where(role => role.Filter is not null)
                .Select(role => (role.Name, role.Filter!))
            ];

    // A list's cars are compared with each other, so none of them is known before all are.
    private bool FromList => _restriction?.Cars is not null;

    /// <summary>True for a car that has not been checked yet.</summary>
    public bool Allows(string id)
    {
        if (_known.TryGetValue(id, out var suits))
            return suits;

        return FromList || RadpackReader.IsArchiveId(id) || (_known[id] = Suits(id, null));
    }

    /// <summary>Whether an already loaded car suits; always true within a list.</summary>
    public bool Allows(string id, Rad3d? car) => FromList || (_known[id] = Suits(id, car));

    /// <summary>A shipped car to show when the player's own does not suit.</summary>
    public string? FirstShipped()
        => BackendGameSparker.cars.TryGetValue(Collection.NFMM, out var cars)
            ? cars.FirstOrDefault(car => BackendCar.IsDrivable(car)
                                         && _restriction?.Allows(car.FileName)
                                         != false
                                         && Allows(car.FileName)
            )?.FileName
            : null;

    /// <summary>Those of <paramref name="ids"/> that suit a role. Pass a whole car list at once.</summary>
    public async Task<IReadOnlySet<string>> FilterAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        // Before the first await: loaded cars belong to the caller's thread.
        var unknown = ids.Where(id => !_known.ContainsKey(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => (Id: id, Loaded: BackendGameSparker.FindLoadedCar(id)))
            .ToArray();

        if (unknown.Length > 0)
        {
            var cars = new ConcurrentDictionary<string, Rad3d>(StringComparer.OrdinalIgnoreCase);
            await Parallel.ForEachAsync(
                unknown,
                new ParallelOptions { MaxDegreeOfParallelism = Downloads, CancellationToken = ct },
                async (entry, token) =>
                {
                    try
                    {
                        if ((entry.Loaded ?? await _read(entry.Id, token)) is { } car && BackendCar.IsDrivable(car))
                            cars[entry.Id] = car;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Logging.Info($"Could not check car '{entry.Id}': {ex.Message}");
                    }
                }
            );

            var suiting = FromList ? GamemodeCars.Suiting(_pools, [.. cars.Values]).ToHashSet() : null;

            foreach (var (id, _) in unknown)
                _known[id] = cars.TryGetValue(id, out var car) && (suiting?.Contains(car) ?? Suits(id, car));
        }

        return ids.Where(id => _known.GetValueOrDefault(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private bool Suits(string id, Rad3d? car) => _pools.Any(pool => GamemodeCars.Suits(pool, id, car));
}
