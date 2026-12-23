namespace NFMWorldLibrary.Navigation;

/// <summary>
/// Supports by cell, in 16x16 tiles. Lookups come in neighbouring cells, so nearly every one
/// lands in the tile used last and costs an array index rather than a hash.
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

        return ref _last[IndexOf(cx, cz)];
    }

    public List<NavSupport>? Find(int cx, int cz)
    {
        var key = StageNavigation.CellKey(cx >> Shift, cz >> Shift);

        if (_last is null || key != _lastKey)
        {
            if (!_tiles.TryGetValue(key, out var tile))
                return null;
            _last = tile;
            _lastKey = key;
        }

        return _last[IndexOf(cx, cz)];
    }

    /// <summary>False when no cell of the square starting at a tile corner was ever assigned.</summary>
    public bool MayHaveCells(int cx, int cz, int size)
    {
        for (var x = cx; x < cx + size; x += 1 << Shift)
        for (var z = cz; z < cz + size; z += 1 << Shift)
            if (_tiles.ContainsKey(StageNavigation.CellKey(x >> Shift, z >> Shift)))
                return true;

        return false;
    }

    public IEnumerable<(int Cx, int Cz, List<NavSupport> Supports)> Cells()
    {
        foreach (var (key, tile) in _tiles)
        {
            var tx = (int)(key >> 32) << Shift;
            var tz = (int)key << Shift;

            for (var i = 0; i < tile.Length; i++)
                if (tile[i] is { } supports)
                    yield return (tx + (i >> Shift), tz + (i & Mask), supports);
        }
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

    private static int IndexOf(int cx, int cz) => ((cx & Mask) << Shift) | (cz & Mask);
}
