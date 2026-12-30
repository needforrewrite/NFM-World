using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NFMWorldLibrary.Collision;

/// <summary>
/// Represents a rectangular boundary for quadtree nodes
/// </summary>
public struct f64Bounds(fix64 x, fix64 y, fix64 width, fix64 height)
{
    public fix64 X = x;
    public fix64 Y = y;
    public fix64 Width = width;
    public fix64 Height = height;

    public readonly fix64 Left => X;
    public readonly fix64 Right => X + Width;
    public readonly fix64 Top => Y;
    public readonly fix64 Bottom => Y + Height;
    public readonly fix64 CenterX => X + Width * fix64.Half;
    public readonly fix64 CenterY => Y + Height * fix64.Half;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(fix64 px, fix64 py)
    {
        return px >= Left && px <= Right && py >= Top && py <= Bottom;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(f64Bounds other)
    {
        return !(other.Left > Right || other.Right < Left || other.Top > Bottom || other.Bottom < Top);
    }
}

/// <summary>
/// Interface for objects that can be stored in a quadtree
/// </summary>
public interface IQuadObject
{
    f64Bounds Bounds { get; }
}

/// <summary>
/// A node in the quadtree hierarchy
/// </summary>
internal class QuadNode<T>(int level, f64Bounds bounds) : List<T>
    where T : IQuadObject
{
    private struct QuadNodeArray : IEnumerable<QuadNode<T>>
    {
        private InlineArray4<QuadNode<T>> Nodes;

        public QuadNode<T> this[int index]
        {
            get => Nodes[index];
            set => Nodes[index] = value;
        }

        public int Length => 4;

        public NodesEnumerator GetEnumerator()
        {
            return new NodesEnumerator(this);
        }

        internal struct NodesEnumerator(QuadNodeArray quadNodeArray) : IEnumerator<QuadNode<T>>
        {
            private int _currentIndex = -1;

            public bool MoveNext()
            {
                _currentIndex++;

                return _currentIndex < quadNodeArray.Length;
            }

            public void Reset()
            {
                _currentIndex = -1;
            }

            public QuadNode<T> Current => quadNodeArray[_currentIndex];

            object IEnumerator.Current => Current;

            public void Dispose()
            {
            }
        }

        IEnumerator<QuadNode<T>> IEnumerable<QuadNode<T>>.GetEnumerator()
        {
            return GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    private const int MaxObjects = 10;
    private const int MaxLevels = 8;

    private f64Bounds _bounds = bounds;
    private QuadNodeArray? _nodes;

    // Each object's extents, index for index, so a point query scans them without touching the objects.
    private readonly List<(fix64 Left, fix64 Right, fix64 Top, fix64 Bottom)> _extents = [];

    private readonly fix64 verticalMidpoint = bounds.X + (bounds.Width * fix64.Half);
    private readonly fix64 horizontalMidpoint = bounds.Y + (bounds.Height * fix64.Half);

    public new void Clear()
    {
        base.Clear();
        _extents.Clear();

        if (_nodes is { } nodes)
        {
            foreach (var t in nodes)
            {
                t.Clear();
            }

            _nodes = null;
        }
    }

    public new void TrimExcess()
    {
        base.TrimExcess();
        _extents.TrimExcess();

        if (_nodes is { } nodes)
        {
            foreach (var t in nodes)
            {
                t.TrimExcess();
            }
        }
    }

    [MemberNotNull(nameof(_nodes))]
    private QuadNodeArray Split()
    {
        fix64 subWidth = _bounds.Width * fix64.Half;
        fix64 subHeight = _bounds.Height * fix64.Half;
        fix64 x = _bounds.X;
        fix64 y = _bounds.Y;

        var nodes = new QuadNodeArray
        {
            [0] = new QuadNode<T>(level + 1, new f64Bounds(x + subWidth, y, subWidth, subHeight)), // NE
            [1] = new QuadNode<T>(level + 1, new f64Bounds(x, y, subWidth, subHeight)), // NW
            [2] = new QuadNode<T>(level + 1, new f64Bounds(x, y + subHeight, subWidth, subHeight)), // SW
            [3] = new QuadNode<T>(level + 1, new f64Bounds(x + subWidth, y + subHeight, subWidth, subHeight)) // SE
        };
        _nodes = nodes;

        return nodes;
    }

    private sbyte GetIndex(f64Bounds objBounds)
    {
        sbyte index = -1;

        bool topQuadrant = (objBounds.Y < horizontalMidpoint && objBounds.Bottom < horizontalMidpoint);
        bool bottomQuadrant = (objBounds.Y > horizontalMidpoint);

        if (objBounds.X < verticalMidpoint && objBounds.Right < verticalMidpoint)
        {
            if (topQuadrant)
                index = 1; // NW
            else if (bottomQuadrant)
                index = 2; // SW
        }
        else if (objBounds.X > verticalMidpoint)
        {
            if (topQuadrant)
                index = 0; // NE
            else if (bottomQuadrant)
                index = 3; // SE
        }

        return index;
    }

    public void Insert(T obj)
    {
        {
            if (_nodes is { } nodes)
            {
                int index = GetIndex(obj.Bounds);

                if (index != -1)
                {
                    nodes[index].Insert(obj);

                    return;
                }
            }
        }

        Add(obj);
        var added = obj.Bounds;
        _extents.Add((added.Left, added.Right, added.Top, added.Bottom));

        if (Count > MaxObjects && level < MaxLevels)
        {
            if (_nodes is not { } nodes)
                nodes = Split();

            int i = 0;

            while (i < Count)
            {
                var entry = this[i];
                int index = GetIndex(entry.Bounds);

                if (index != -1)
                {
                    nodes[index].Insert(entry);
                    RemoveAt(i);
                    _extents.RemoveAt(i);
                }
                else
                {
                    i++;
                }
            }
        }
    }

    public void Retrieve(List<T> returnObjects, f64Bounds area)
    {
        int index = GetIndex(area);

        if (index != -1 && _nodes is { } nodes)
        {
            nodes[index].Retrieve(returnObjects, area);
        }
        else
        {
            if (_nodes is { } nodes1)
            {
                foreach (var t in nodes1)
                {
                    if (t._bounds.Intersects(area))
                        t.Retrieve(returnObjects, area);
                }
            }
        }

        var span = CollectionsMarshal.AsSpan(this);

        foreach (ref readonly var obj in span)
        {
            if (obj.Bounds.Intersects(area))
                returnObjects.Add(obj);
        }
    }

    public IEnumerable<T> RetrieveEnumerable(f64Bounds area)
    {
        int index = GetIndex(area);

        if (index != -1 && _nodes is { } nodes)
        {
            foreach (var obj in nodes[index].RetrieveEnumerable(area))

                yield return obj;
        }
        else
        {
            if (_nodes is { } nodes1)
            {
                foreach (var t in nodes1)
                {
                    if (t._bounds.Intersects(area))
                    {
                        foreach (var obj in t.RetrieveEnumerable(area))

                            yield return obj;
                    }
                }
            }
        }

        foreach (var obj in this)
        {
            if (obj.Bounds.Intersects(area))

                yield return obj;
        }
    }

    public void RetrievePoint(List<T> returnObjects, fix64 x, fix64 y)
    {
        if (_nodes is { } nodes)
        {
            if (x == verticalMidpoint || y == horizontalMidpoint)
            {
                // Both children include their shared edge.
                foreach (var child in nodes)
                    if (child._bounds.Contains(x, y))
                        child.RetrievePoint(returnObjects, x, y);
            }
            else
            {
                var west = x < verticalMidpoint;
                var index = y < horizontalMidpoint ? (west ? 1 : 0) : (west ? 2 : 3);
                nodes[index].RetrievePoint(returnObjects, x, y);
            }
        }

        var extents = CollectionsMarshal.AsSpan(_extents);

        for (var i = 0; i < extents.Length; i++)
        {
            ref readonly var e = ref extents[i];
            if (x >= e.Left && x <= e.Right && y >= e.Top && y <= e.Bottom)
                returnObjects.Add(this[i]);
        }
    }

    internal void RetrieveFour(
        List<T>[] hits,
        ReadOnlySpan<fix64> x,
        ReadOnlySpan<fix64> y,
        fix64 left,
        fix64 right,
        fix64 top,
        fix64 bottom
    )
    {
        if (_nodes is { } nodes)
        {
            if ((left <= verticalMidpoint && right >= verticalMidpoint)
                || (top <= horizontalMidpoint && bottom >= horizontalMidpoint))
            {
                // From the first split, preserve each point's inclusive edge traversal.
                for (int k = 0; k < 4; k++)
                    RetrievePoint(hits[k], x[k], y[k]);

                return;
            }

            var west = right < verticalMidpoint;
            var index = bottom < horizontalMidpoint ? (west ? 1 : 0) : (west ? 2 : 3);
            nodes[index].RetrieveFour(hits, x, y, left, right, top, bottom);
        }

        var extents = CollectionsMarshal.AsSpan(_extents);

        for (int i = 0; i < extents.Length; i++)
        {
            ref readonly var e = ref extents[i];

            if (right < e.Left || left > e.Right || bottom < e.Top || top > e.Bottom)
                continue;
            for (int k = 0; k < 4; k++)
                if (x[k] >= e.Left && x[k] <= e.Right && y[k] >= e.Top && y[k] <= e.Bottom)
                    hits[k].Add(this[i]);
        }
    }

    public IEnumerable<T> RetrievePointEnumerable(fix64 x, fix64 y)
    {
        if (_nodes is { } nodes)
        {
            int index = GetIndex(new f64Bounds(x, y, 0, 0));

            if (index != -1)
            {
                foreach (var obj in nodes[index].RetrievePointEnumerable(x, y))

                    yield return obj;
            }
            else
            {
                foreach (var t in nodes)
                {
                    if (t._bounds.Contains(x, y))
                    {
                        foreach (var obj in t.RetrievePointEnumerable(x, y))

                            yield return obj;
                    }
                }
            }
        }

        foreach (var obj in this)
        {
            if (obj.Bounds.Contains(x, y))

                yield return obj;
        }
    }

    public int CountObjects()
    {
        int count = Count;

        if (_nodes is { } nodes)
        {
            foreach (var t in nodes)
                count += t.CountObjects();
        }

        return count;
    }

    public void GetAllObjects(List<T> list)
    {
        list.AddRange(this);

        if (_nodes is { } nodes)
        {
            foreach (var t in nodes)
                t.GetAllObjects(list);
        }
    }

    public IEnumerable<T> EnumerateObjects()
    {
        foreach (var obj in this)

            yield return obj;

        if (_nodes is { } nodes)
        {
            foreach (var t in nodes)
            {
                foreach (var obj in t.EnumerateObjects())

                    yield return obj;
            }
        }
    }
}

/// <summary>
/// Quadtree spatial data structure for efficient 2D collision detection and queries
/// </summary>
public class QuadTree<T> where T : IQuadObject
{
    private readonly QuadNode<T> _root;
    private f64Bounds _bounds;

    public QuadTree(fix64 x, fix64 y, fix64 width, fix64 height)
    {
        _bounds = new f64Bounds(x, y, width, height);
        _root = new QuadNode<T>(0, _bounds);
    }

    public QuadTree(f64Bounds bounds)
    {
        _bounds = bounds;
        _root = new QuadNode<T>(0, _bounds);
    }

    public void Clear()
    {
        _root.Clear();
    }

    public void Insert(T obj)
    {
        _root.Insert(obj);
    }

    public List<T> Retrieve(f64Bounds area)
    {
        var returnObjects = new List<T>();
        _root.Retrieve(returnObjects, area);

        return returnObjects;
    }

    public void Retrieve(List<T> returnObjects, f64Bounds area)
    {
        _root.Retrieve(returnObjects, area);
    }

    public List<T> RetrievePoint(fix64 x, fix64 y)
    {
        var returnObjects = new List<T>();
        _root.RetrievePoint(returnObjects, x, y);

        return returnObjects;
    }

    public void RetrievePoint(List<T> returnObjects, fix64 x, fix64 y)
    {
        _root.RetrievePoint(returnObjects, x, y);
    }

    internal void RetrieveFour(List<T>[] hits, ReadOnlySpan<fix64> x, ReadOnlySpan<fix64> y)
    {
        var left = x[0];
        var right = left;
        var top = y[0];
        var bottom = top;

        for (int k = 0; k < 4; k++)
        {
            hits[k].Clear();
            left = fix64.Min(left, x[k]);
            right = fix64.Max(right, x[k]);
            top = fix64.Min(top, y[k]);
            bottom = fix64.Max(bottom, y[k]);
        }

        _root.RetrieveFour(hits, x, y, left, right, top, bottom);
    }

    public int CountObjects()
    {
        return _root.CountObjects();
    }

    public List<T> GetAllObjects()
    {
        var list = new List<T>();
        _root.GetAllObjects(list);

        return list;
    }

    public void Rebuild(IEnumerable<T> objects)
    {
        Clear();
        foreach (var obj in objects)
            Insert(obj);
    }

    public void TrimExcess()
    {
        _root.TrimExcess();
    }

    public f64Bounds Bounds => _bounds;
}
