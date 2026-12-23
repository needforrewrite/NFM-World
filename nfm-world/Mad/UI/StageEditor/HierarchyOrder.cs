namespace NFMWorld.UI;

internal static class HierarchyOrder
{
    internal static void AddRange(List<int> visible, HashSet<int> selected, int anchor, int target)
    {
        int start = selected.Contains(anchor) ? visible.IndexOf(anchor) : -1;
        int end = visible.IndexOf(target);

        if (start < 0 || end < 0)
        {
            selected.Add(target);

            return;
        }

        for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
            selected.Add(visible[i]);
    }

    internal static int AfterSources(IEnumerable<int> order, IReadOnlySet<int> sources)
    {
        int count = 0, after = -1;

        foreach (int id in order)
        {
            count++;
            if (sources.Contains(id))
                after = count;
        }

        return after < 0 ? count : after;
    }
}
