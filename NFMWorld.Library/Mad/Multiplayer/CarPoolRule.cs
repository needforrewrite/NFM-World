namespace NFMWorldLibrary.Multiplayer;

/// <summary>
/// The cars of a game's car list that its gamemode may hand out, frozen when the race starts so that
/// every participant downloads the same ones. The lobby sets it; a client's value is dropped.
/// </summary>
public static class CarPoolRule
{
    public const string RuleName = "car_pool";

    /// <summary>Keeps the download before a race short however long the list is.</summary>
    public const int MaxCars = MatchGameplayInfo.MaxPlayers;

    public static string[] Read(IReadOnlyDictionary<string, string> parameters)
        => parameters.GetValueOrDefault(RuleName)?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Draws the pool: the cars the players brought first, then others from the list at random.</summary>
    public static void Draw(MatchGameplayInfo match)
    {
        match.Parameters.Remove(RuleName);

        if (MultiplayerCarRestriction.Find(match.Parameters.GetValueOrDefault(MultiplayerCarRestriction.RuleName))
            is not { Cars: { } list } restriction)
            return;

        var others = list.Where(restriction.Allows).ToArray();
        Random.Shared.Shuffle(others);
        var cars = match.Players.Values.Select(player => player.CarName)
            .Where(restriction.Allows)
            .Concat(others)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxCars)
            .ToArray();

        if (cars.Length > 0)
            match.Parameters[RuleName] = string.Join(',', cars);
    }
}
