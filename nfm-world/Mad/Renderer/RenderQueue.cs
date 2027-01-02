using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using NFMWorld.Graphics;
using BoundingSphere = Maxine.Extensions.Mathematics.BoundingSphere;

namespace NFMWorld;

/// <summary>
/// Unified render queue that collects both instanced draws (batched by render element)
/// and immediate draws (deferred, sorted by <see cref="SortKey"/>). Replaces the
/// <c>RenderDataCache</c> inner class of <c>Scene</c>.
/// </summary>
public class RenderQueue(IGraphicsDevice graphicsDevice) : IDisposable
{
    private const int InstanceStrideBytes = InstanceData.Stride;

    // ── Instanced queue (migrated from RenderDataCache) ──

    private sealed class CachedInstancedGroup(List<InstanceData> instances)
    {
        public readonly List<InstanceData> Instances = instances;
        public IBuffer? VertexBuffer;
        public int HashCode;
        public long LastUsedFrame;
    }

    private class DrawCallList
    {
        public List<IImmediateRenderElement>? ImmediateDraws;
        public Dictionary<IInstancedRenderElement, CachedInstancedGroup>? InstancedDraws;
    }

    private readonly Dictionary<SortKey, DrawCallList> _draws = new();
    private List<SortKey> _sortKeys = [];

    private readonly List<IInstancedRenderElement> _elementsToPrune = [];
    private long _frame;

    private Camera? _camera;
    private Lighting? _lighting;
    internal float? GroundHeight { get; set; }

    // ── Public API ──

    /// <summary>
    /// Clears queued draws, starting a new frame unless this is another pass of the current frame.
    /// Cached instance buffers are pruned after two complete unused frames.
    /// </summary>
    public void Clear(bool beginFrame = true)
    {
        GroundHeight = null;
        if (beginFrame)
            _frame++;

        foreach (var (_, drawCall) in _draws)
        {
            if (drawCall.InstancedDraws is { } instancedDraws)
            {
                _elementsToPrune.Clear();

                foreach (var (element, group) in instancedDraws)
                {
                    if (beginFrame && _frame - group.LastUsedFrame > 2)
                    {
                        _elementsToPrune.Add(element);
                    }

                    CollectionsMarshal.SetCount(group.Instances, 0);
                }

                foreach (var element in _elementsToPrune)
                {
                    if (drawCall.InstancedDraws.TryGetValue(element, out var group))
                    {
                        group.VertexBuffer?.Dispose();
                        drawCall.InstancedDraws.Remove(element);
                    }
                }
            }

            drawCall.ImmediateDraws?.Clear();
        }
    }

    internal bool IsVisible(in BoundingSphere sphere)
    {
        CheckBegin();

        // Off-screen casters can shadow visible ground. Mesh radii round down to whole units.
        if (_lighting?.CascadeLightCamera is { } cascade)
            return cascade.Frustum.Intersects(new BoundingSphere(sphere.Center, sphere.Radius + 1));

        return _camera.Frustum.Intersects(sphere)
               && Vector3.DistanceSquared(_camera.Position, sphere.Center)
               <= CameraSettings.RenderDistanceSqr + sphere.Radius * sphere.Radius;
    }

    /// <summary>
    /// Queue an instanced draw. Draws with the same <paramref name="element"/> and
    /// <paramref name="key"/> are batched into a single GPU instanced draw call.
    /// </summary>
    public void AddInstanced(IInstancedRenderElement element, in InstanceData data, SortKey key, BoundingSphere? bsphere = null)
    {
        CheckBegin();

        if (bsphere is { } sphere && !IsVisible(sphere))
            return;

        ref var innerCache = ref CollectionsMarshal.GetValueRefOrAddDefault(_draws, key, out var exists);

        if (!exists)
        {
            innerCache = new DrawCallList();
        }

        var instancedDraws = innerCache!.InstancedDraws ??= [];

        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(instancedDraws, element, out var exists1);

        if (!exists1)
        {
            entry = new CachedInstancedGroup([data]);
        }
        else
        {
            entry!.Instances.Add(data);
        }

        entry!.LastUsedFrame = _frame;
    }

    /// <summary>
    /// Queue an immediate (non-instanced) draw. Deferred draws are sorted by
    /// <paramref name="sortKey"/> before execution in <see cref="Flush"/>.
    /// </summary>
    public void AddImmediate(SortKey sortKey, IImmediateRenderElement element)
    {
        ref var values = ref CollectionsMarshal.GetValueRefOrAddDefault(_draws, sortKey, out var exists);

        if (!exists)
        {
            values = new DrawCallList();
        }

        var immediateDraws = values!.ImmediateDraws ??= [];
        immediateDraws.Add(element);
    }

    /// <summary>
    /// Execute all queued draws in the correct order, recording into <paramref name="cb"/> - the
    /// single command buffer the caller acquired for this frame/pass (see
    /// <see cref="IGraphicsDevice.AcquireCommandBuffer"/>'s "one at a time" rule; this method
    /// itself never acquires or submits one).
    /// </summary>
    public void Flush(ICommandBuffer cb)
    {
        CheckBegin();

        _sortKeys.Clear();
        _sortKeys.AddRange(_draws.Keys);
        _sortKeys.Sort(SortKey.CompareGroundLast);

        foreach (var sortKey in _sortKeys)
        {
            if (_draws[sortKey].InstancedDraws is not { } groups)
                continue;

            foreach (var group in groups.Values)
            {
                if (group.Instances.Count == 0)
                    continue;

                if (sortKey.Bucket == RenderBucket.StagePieces && GroundHeight is { } height)
                {
                    foreach (ref var instance in CollectionsMarshal.AsSpan(group.Instances))
                        instance.SetGroundPlane(height);
                }

                PrepareInstances(cb, group);
            }
        }

        MeshPass.Write(cb, _camera, _lighting);

        foreach (var sortKey in _sortKeys)
        {
            var draw = _draws[sortKey];

            // draw immediates

            if (draw.ImmediateDraws is { } immediateDraws)
            {
                foreach (var element in immediateDraws)
                {
                    element.Render(cb, _camera, _lighting);
                }
            }

            // draw instanced batches

            if (draw.InstancedDraws is { } instancedDraws)
            {
                foreach (var (renderElement, cachedGroup) in instancedDraws)
                {
                    var instances = cachedGroup.Instances;

                    if (instances.Count == 0)
                        continue;

                    renderElement.Render(cb, _camera, _lighting, cachedGroup.VertexBuffer!, instances.Count);
                }
            }
        }
    }

    private void PrepareInstances(ICommandBuffer cb, CachedInstancedGroup group)
    {
        var instances = group.Instances;
        var currentHashCode = GetInstanceDataHashCode(CollectionsMarshal.AsSpan(instances));
        var requiredBytes = checked(instances.Count * InstanceStrideBytes);

        if (group.VertexBuffer != null
            && currentHashCode == group.HashCode
            && group.VertexBuffer.SizeInBytes >= requiredBytes)
            return;

        var instanceBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(instances));

        if (group.VertexBuffer == null || group.VertexBuffer.SizeInBytes < requiredBytes)
        {
            var oldCapacity = (group.VertexBuffer?.SizeInBytes ?? 0) / InstanceStrideBytes;
            var maxCapacity = int.MaxValue / InstanceStrideBytes;
            var capacity = Math.Max(
                instances.Count,
                Math.Max(4, oldCapacity <= maxCapacity / 2 ? oldCapacity * 2 : maxCapacity)
            );
            var buffer = graphicsDevice.CreateBuffer(
                new BufferDesc(BufferKind.Vertex, BufferUsage.Dynamic, checked(capacity * InstanceStrideBytes)),
                instanceBytes
            );
            group.VertexBuffer?.Dispose();
            group.VertexBuffer = buffer;
        }
        else
        {
            cb.UpdateBuffer(group.VertexBuffer, instanceBytes);
        }

        group.HashCode = currentHashCode;
    }

    [MemberNotNull(nameof(_camera))]
    private void CheckBegin()
    {
        if (_camera is null)
        {
            ThrowNotBeganYet();
        }

        return;

        [DoesNotReturn]
        static void ThrowNotBeganYet()
        {
            throw new InvalidOperationException($"Did not call {nameof(RenderQueue)}.{nameof(Begin)} yet");
        }
    }

    // ── Cleanup ──

    ~RenderQueue()
    {
        Dispose(false);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        foreach (var (_, innerCache) in _draws)
        {
            if (innerCache.InstancedDraws is { } instances)
            {
                foreach (var (_, group) in instances)
                {
                    group.VertexBuffer?.Dispose();
                }
            }
        }

        if (disposing)
        {
            _draws.Clear();
            _sortKeys.Clear();
        }
    }

    // ── Hash / equality helpers ──

    private static int GetInstanceDataHashCode<T>(ReadOnlySpan<T> data) where T : notnull
    {
        var hc = data.Length;

        foreach (ref readonly var val in data)
        {
            hc = unchecked(hc * 314159 + val.GetHashCode());
        }

        return hc;
    }

    public void Begin(Camera camera, Lighting? lighting)
    {
        _camera = camera;
        _lighting = lighting;
    }
}
