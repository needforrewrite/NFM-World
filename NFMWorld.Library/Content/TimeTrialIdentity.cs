namespace NFMWorldLibrary.Content;

/// <summary>
/// Recognises the player's own runs on a leaderboard.
/// </summary>
public static class TimeTrialIdentity
{
    /// <summary>
    /// Whether a leaderboard row is the player's own upload of the run they already hold locally.
    /// The uploader sends the exact recording it saved as the best, so offering both would race the
    /// same ghost twice.
    /// </summary>
    public static bool IsOwnBestUpload(string? accountName, int localTicks, string? username, int ticks)
        => localTicks > 0
           && ticks == localTicks
           && !string.IsNullOrEmpty(accountName)
           && string.Equals(accountName, username, StringComparison.OrdinalIgnoreCase);
}
