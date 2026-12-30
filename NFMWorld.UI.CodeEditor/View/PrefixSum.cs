namespace NFMWorld.Reactor.CodeEditing;

/// <summary>
/// Per-index counts with <c>O(log n)</c> prefix sums, point updates and position lookup
/// (a Fenwick tree).
/// </summary>
public sealed class PrefixSum
{
    private int[] _values;
    private long[] _tree;

    public PrefixSum() : this([])
    {
    }

    public PrefixSum(IEnumerable<int> values)
    {
        _values = values.ToArray();
        _tree = new long[_values.Length + 1];
        Rebuild();
    }

    private void Rebuild()
    {
        var n = _values.Length;
        Array.Clear(_tree);

        for (var i = 0; i < n; i++)
        {
            var j = i + 1;
            _tree[j] += _values[i];
            var parent = j + (j & -j);
            if (parent <= n)
                _tree[parent] += _tree[j];
        }
    }

    /// <summary>Number of values.</summary>
    public int Count => _values.Length;

    public bool IsEmpty => _values.Length == 0;

    /// <summary>The value at <paramref name="index"/>.</summary>
    public int Value(int index) => _values[index];

    /// <summary>Sets the value at <paramref name="index"/>.</summary>
    public void Set(int index, int value)
    {
        var old = _values[index];
        _values[index] = value;
        var delta = (long)value - old;
        var j = index + 1;

        while (j < _tree.Length)
        {
            _tree[j] += delta;
            j += j & -j;
        }
    }

    /// <summary>Replaces <paramref name="removeCount"/> values from <paramref name="start"/> with <paramref name="newValues"/>.</summary>
    public void Splice(int start, int removeCount, IEnumerable<int> newValues)
    {
        var list = new List<int>(_values);
        list.RemoveRange(start, removeCount);
        list.InsertRange(start, newValues);
        _values = list.ToArray();
        Array.Resize(ref _tree, _values.Length + 1);
        Rebuild();
    }

    /// <summary>Sum of the values before <paramref name="index"/>.</summary>
    public long Prefix(int index)
    {
        long sum = 0;
        var j = Math.Min(Math.Max(index, 0), _values.Length);

        while (j > 0)
        {
            sum += _tree[j];
            j -= j & -j;
        }

        return sum;
    }

    /// <summary>Sum of all values.</summary>
    public long Total => Prefix(_values.Length);

    /// <summary>
    /// The index whose span contains <paramref name="position"/> (0-based within the total),
    /// and the offset within it. Positions past the end clamp to the last non-empty index.
    /// </summary>
    public (int Index, int Offset) Find(long position)
    {
        var n = _values.Length;

        if (n == 0)
            return (0, 0);
        var total = Total;

        if (total == 0)
            return (0, 0);
        position = Math.Min(position, total - 1);
        var index = 0;
        var step = 1;
        while (step < n)
            step <<= 1;

        while (step > 0)
        {
            var next = index + step;

            if (next <= n && _tree[next] <= position)
            {
                index = next;
                position -= _tree[next];
            }

            step >>= 1;
        }

        return (index, (int)position);
    }
}
