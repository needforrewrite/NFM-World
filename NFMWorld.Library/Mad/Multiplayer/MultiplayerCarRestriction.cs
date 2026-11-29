using NFMWorldLibrary.Backend;
using NFMWorldLibrary.Radpack;

namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// The car pool a game allows. A shipped collection is selected by <see cref="Collection"/> and
/// optional <see cref="Class"/>; a published archive list by <see cref="Cars"/>, whose ids are
/// canonical archive references.
/// </summary>
public sealed record MultiplayerCarRestriction(
    string Id,
    string Label,
    Collection? Collection = null,
    string? Class = null,
    IReadOnlySet<string>? Cars = null
)
{
    public const string RuleName = "car_restriction";
    public static MultiplayerCarRestriction All { get; } = new("all", "All cars");

    public static IReadOnlyList<MultiplayerCarRestriction> Options { get; } =
    [
        All,
        new("nfmm", "NFMM · Any class", NFMWorldLibrary.Collection.NFMM),
        new("nfmm-a", "NFMM · Class A", NFMWorldLibrary.Collection.NFMM, "A"),
        new("nfmm-b", "NFMM · Class B", NFMWorldLibrary.Collection.NFMM, "B"),
        new("nfmm-c", "NFMM · Class C", NFMWorldLibrary.Collection.NFMM, "C"),
        new("elo", "ELO · Any class", NFMWorldLibrary.Collection.Elo),
        new("elo-s", "ELO · Class S", NFMWorldLibrary.Collection.Elo, "S"),
        new("elo-a", "ELO · Class A", NFMWorldLibrary.Collection.Elo, "A"),
        new("elo-b", "ELO · Class B", NFMWorldLibrary.Collection.Elo, "B")
    ];

    /// <summary>True when the pool is an archive list, so archive cars can be eligible.</summary>
    public bool AllowsArchiveCars => Cars is not null;

    /// <summary>The archive list's public id when this restriction names one, else null.</summary>
    public string? ListPublicId =>
        Id.StartsWith(MultiplayerCarLists.RestrictionPrefix, StringComparison.Ordinal)
            ? Id[MultiplayerCarLists.RestrictionPrefix.Length..]
            : null;

    /// <summary>
    /// Resolves a rule value. An unknown <c>list:</c> id returns null - never "all cars" - so a
    /// curated pool cannot silently widen when its list is unpublished or not loaded yet.
    /// </summary>
    public static MultiplayerCarRestriction? Find(string? id)
    {
        id = id switch
        {
            "nfmm-b+" => "nfmm-b",
            "nfmm-c+" or "nfmm-c-" => "nfmm-c",
            _ => id
        };

        if (id is not null && id.StartsWith(MultiplayerCarLists.RestrictionPrefix, StringComparison.Ordinal))
        {
            var list = MultiplayerCarLists.Find(id[MultiplayerCarLists.RestrictionPrefix.Length..]);

            if (list is null)

                return null;

            return new MultiplayerCarRestriction(
                id,
                list.Name,
                Cars: new HashSet<string>(list.Cars, StringComparer.Ordinal)
            );
        }

        return id is null ? All : Options.FirstOrDefault(option => option.Id == id);
    }

    public bool Allows(string? carId)
    {
        if (!MultiplayerContentPolicy.IsAcceptedCar(carId))

            return false;

        carId = RadpackReader.Identity(carId!.Replace('\\', '/').Trim());

        if (Cars is not null)

            return Cars.Contains(carId);

        return Collection is not { } collection
               || (BackendGameSparker.cars.TryGetValue(collection, out var cars)
                   && cars.Any(car => car is not null && car.FileName == carId && MatchesClass(car.Stats.Class)));
    }

    public string? PickBotCar()
    {
        if (Cars is { } pool)

            return pool.FirstOrDefault(car => MultiplayerContentPolicy.IsAcceptedCar(car));

        if (Collection is not { } collection)

            return MultiplayerContentPolicy.DefaultCar;

        return BackendGameSparker.cars.TryGetValue(collection, out var cars)
            ? cars.FirstOrDefault(car => car is not null && MatchesClass(car.Stats.Class) && BackendCar.IsDrivable(car))?.FileName
            : null;
    }

    private bool MatchesClass(string? carClass)
    {
        if (Collection == NFMWorldLibrary.Collection.NFMM)
            carClass = carClass?.TrimEnd('+', '-', '−');

        return Class is null || string.Equals(Class, carClass, StringComparison.OrdinalIgnoreCase);
    }
}
