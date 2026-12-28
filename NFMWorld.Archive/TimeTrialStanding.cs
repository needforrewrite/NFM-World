namespace NFMWorld.Archive;

/// <summary>One ranked row on a board, as the leaderboard orders it.</summary>
public readonly record struct TimeTrialBoardRow(int Id, string Username, int TotalTicks);

/// <summary>Where an upload lands on its board and who it pushed down.</summary>
public sealed record TimeTrialStanding(int Position, int Total, string? DisplacedUsername, bool IsBoardRecord)
{
    /// <summary>
    /// Ranks <paramref name="totalTicks"/> among the ranked rows already on the board. The leaderboard
    /// orders by time then id, so a new row lands after equal times while an existing row keeps its id.
    /// <paramref name="uploaderRowId"/> is the uploader's own row when one exists, so an improvement that
    /// keeps its place is not said to have displaced itself.
    /// </summary>
    public static TimeTrialStanding For(IReadOnlyList<TimeTrialBoardRow> board, int? uploaderRowId, int totalTicks)
    {
        var ordered = board.OrderBy(row => row.TotalTicks).ThenBy(row => row.Id).ToList();
        var selfId = uploaderRowId ?? int.MaxValue;
        var ahead = ordered.Count(
            row => row.Id != selfId && (row.TotalTicks < totalTicks || (row.TotalTicks == totalTicks && row.Id < selfId))
        );
        var position = ahead + 1;
        var total = ordered.Count + (ordered.Any(row => row.Id == selfId) ? 0 : 1);
        var displaced = position <= ordered.Count && ordered[position - 1].Id != selfId
            ? ordered[position - 1].Username
            : null;
        var record = !ordered.Any(row => row.Id != selfId && row.TotalTicks < totalTicks);

        return new TimeTrialStanding(position, total, displaced, record);
    }
}
