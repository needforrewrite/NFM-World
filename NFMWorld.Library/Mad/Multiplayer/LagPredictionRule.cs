namespace NFMWorldLibrary.Multiplayer;

/// The optional per-race lag prediction flag, carried as a reserved entry in the gamemode
/// parameters every multiplayer race already sends. It is not a gamemode plugin option:
/// the lobby offers it for every gamemode, and the server stores it alongside the chosen
/// rules so it reaches players and spectators in the match parameters unchanged.
public static class LagPredictionRule
{
    /// The reserved parameter key. Gamemode plugins must not declare a property with this name.
    public const string RuleName = "nfmw_lag_prediction";

    public const string EnabledValue = "true";
    public const string DisabledValue = "false";

    /// Only the enabled value turns prediction on; an absent key uses the creation default.
    public static bool IsEnabled(IReadOnlyDictionary<string, string>? parameters)
        => parameters is null
           || !parameters.TryGetValue(RuleName, out var value)
           || Normalize(value) == EnabledValue;


    /// The canonical stored value: "true" only for an explicit enable, "false" otherwise.
    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), EnabledValue, StringComparison.OrdinalIgnoreCase)
            ? EnabledValue
            : DisabledValue;
}
