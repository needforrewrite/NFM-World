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
        const int maxSeparate = 3;
        var known = previous?.Items.Select(item => item.Id).ToHashSet() ?? [];
        var items = current.Items.ToDictionary(item => item.Id);
        var earned = (current.Owned ?? []).Where(item => item.New && !known.Contains(item.Id)).ToArray();

        if (earned.Length > maxSeparate || previous is null && earned.Length > 0)
            yield return new InventoryNotice(
                $"{earned.Length} new item{(earned.Length == 1 ? "" : "s")}",
                "They are in your garage inventory.",
                Unlocked: "New items"
            );
        else
            foreach (var info in earned)
                if (items.TryGetValue(info.Id, out var item))
                    yield return info.Achievement is { } achievement
                        ? new InventoryNotice(
                            achievement.Name,
                            $"{achievement.Goal}\nYour reward: {item.Name}",
                            item,
                            IsNew: true,
                            Unlocked: "Achievement unlocked",
                            IsAchievement: true
                        )
                        : new InventoryNotice(item.Name, info.From, item, IsNew: true, Unlocked: "New item");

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
