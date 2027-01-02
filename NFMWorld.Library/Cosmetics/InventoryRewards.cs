namespace NFMWorldLibrary.Cosmetics;

/// <param name="Item">Shown with the notice when it is about a single item.</param>
/// <param name="IsNew">False for an item the player had already.</param>
/// <param name="Unlocked">Says what was unlocked, for a notice worth celebrating.</param>
/// <param name="IsAchievement">The item is the reward of an achievement, which the title names.</param>
public sealed record InventoryNotice(
    string Title,
    string Message,
    CosmeticItem? Item = null,
    bool IsNew = false,
    string? Unlocked = null,
    bool IsAchievement = false
);

/// <summary>What to tell a player about when their inventory changes.</summary>
public static class InventoryRewards
{
    /// <summary>Notices for what <paramref name="current"/> has that <paramref name="previous"/> had not.</summary>
    public static IEnumerable<InventoryNotice> Between(
        InventoryResponse? previous,
        InventoryResponse current
    )
    {
        var known = previous?.Items.Select(item => item.Id).ToHashSet() ?? [];
        var count = (current.Owned ?? []).Count(item => item.New && !known.Contains(item.Id));

        if (count > 0)
            yield return new InventoryNotice($"You got {count} new item{(count == 1 ? "" : "s")}!", "", IsNew: true);

        // Points only ever rise through duplicate drops.
        if (previous is null || current.MadnessPoints <= previous.MadnessPoints)
            yield break;

        var points = current.MadnessPoints - previous.MadnessPoints;

        // Several duplicates at once do not add up to the last one, and are not named.
        yield return current.LastDuplicate is { } duplicate && duplicate.Points == points
            ? new InventoryNotice(
                "Duplicate drop: " + duplicate.Item.Name,
                $"You already own it, so you got {points} Madness Points.",
                duplicate.Item
            )
            : new InventoryNotice("Duplicate drop", $"You already own it, so you got {points} Madness Points.");
    }
}
