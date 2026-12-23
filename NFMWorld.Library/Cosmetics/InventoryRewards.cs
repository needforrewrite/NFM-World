namespace NFMWorldLibrary.Cosmetics;

/// <summary>What to tell a player about when their inventory changes.</summary>
public static class InventoryRewards
{
    /// <summary>Notices for what <paramref name="current"/> has that <paramref name="previous"/> had not.</summary>
    public static IEnumerable<(string Title, string Message, CosmeticItem? Item)> Between(
        InventoryResponse? previous,
        InventoryResponse current
    )
    {
        const int maxSeparate = 3;
        var known = previous?.Items.Select(item => item.Id).ToHashSet() ?? [];
        var items = current.Items.ToDictionary(item => item.Id);
        var earned = (current.Owned ?? []).Where(item => item.New && !known.Contains(item.Id)).ToArray();

        if (earned.Length > maxSeparate || previous is null && earned.Length > 0)
            yield return (
                "New items",
                $"{earned.Length} new item{(earned.Length == 1 ? "" : "s")} in your garage inventory.",
                null
            );
        else
            foreach (var info in earned)
                if (items.TryGetValue(info.Id, out var item))
                    yield return ("New item: " + item.Name, info.From, item);

        // Points only ever rise through duplicate drops.
        if (previous is not null && current.MadnessPoints > previous.MadnessPoints)
            yield return (
                "Duplicate drop",
                $"You already own it, so you got {current.MadnessPoints - previous.MadnessPoints} Madness Points.",
                null
            );
    }
}
