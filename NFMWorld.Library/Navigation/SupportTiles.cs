namespace NFMWorldLibrary.Navigation;

/// <summary>
/// One search's cell supports, in 16x16 tiles. A search looks up neighbouring cells, so nearly
/// every lookup lands in the tile used last and costs an array index rather than a hash.
/// </summary>
internal sealed class SupportTiles
{
    private const int Shift = 4;
    private const int Mask = (1 << Shift) - 1;

    private readonly Dictionary<long, List<NavSupport> ?[]> _tiles = [];
    private readonly Stack<List<NavSupport> ?[]> _free = new();
    private List<NavSupport> ?[]? _last;
    private long _lastKey;

    /// <summary>The cell's entry, null until it is assigned.</summary>
    public ref List<NavSupport>? Slot(int cx, int cz)
    {
        var key = StageNavigation.CellKey(cx >> Shift, cz >> Shift);

        if (_last is null || key != _lastKey)
        {
            if (!_tiles.TryGetValue(key, out var tile))
            {
                if (!_free.TryPop(out tile))
                    tile = new List<NavSupport> ?[1 << (2 * Shift)];
                _tiles.Add(key, tile);
            }

            _last = tile;
            _lastKey = key;
        }

        return ref _last[((cx & Mask) << Shift) | (cz & Mask)];
    }

    public void Clear()
    {
        foreach (var tile in _tiles.Values)
        {
            Array.Clear(tile);
            _free.Push(tile);
        }

        _tiles.Clear();
        _last = null;
    }
}
