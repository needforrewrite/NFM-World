using NFMWorldLibrary.Backend;

namespace NFMWorldLibrary.Multiplayer;

public sealed record MultiplayerCarRestriction(string Id, string Label, Collection? Collection = null, string? Class = null)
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

    public static MultiplayerCarRestriction? Find(string? id)
    {
        id = id switch
        {
            "nfmm-b+" => "nfmm-b",
            "nfmm-c+" or "nfmm-c-" => "nfmm-c",
            _ => id
        };

        return id is null ? All : Options.FirstOrDefault(option => option.Id == id);
    }

    public bool Allows(string? carId)
    {
        if (!MultiplayerContentPolicy.IsAcceptedCar(carId))

            return false;

        return Collection is not { } collection
               || (BackendGameSparker.cars.TryGetValue(collection, out var cars)
                   && cars.Any(car => car is not null && car.FileName == carId && MatchesClass(car.Stats.Class)));
    }

    public string? PickBotCar()
    {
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
