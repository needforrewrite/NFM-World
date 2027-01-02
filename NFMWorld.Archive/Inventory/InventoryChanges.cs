namespace NFMWorld.Archive.Inventory;

internal sealed class InventoryChanges : IDisposable
{
    private static readonly Dictionary<int, HashSet<InventoryChanges>> Listeners = [];
    private readonly TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _userId;

    public InventoryChanges(int userId)
    {
        _userId = userId;

        lock (Listeners)
        {
            if (!Listeners.TryGetValue(userId, out var group))
                Listeners[userId] = group = [];
            group.Add(this);
        }
    }

    public static void Signal(int userId)
    {
        lock (Listeners)
            if (Listeners.TryGetValue(userId, out var group))
                foreach (var listener in group)
                    listener._changed.TrySetResult();
    }

    public async Task<bool> WaitAsync(CancellationToken ct)
    {
        try
        {
            await _changed.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (Listeners)
        {
            var group = Listeners[_userId];
            group.Remove(this);
            if (group.Count == 0)
                Listeners.Remove(_userId);
        }
    }
}
