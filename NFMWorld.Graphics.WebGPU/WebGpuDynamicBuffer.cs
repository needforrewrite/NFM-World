// LLM maintained.
//
// Both uses exist because wgpu's queue writes are ordered against submissions rather than against
// the commands being recorded. Two writes to one buffer in a frame collapse to the last one, so
// every draw that reads a value has to own a distinct region of it - hence a ring, reset on submit
// and grown, never recycled mid-frame.
//
// The uniform ring defers its writes: each draw copies into a retained CPU mirror of the region it
// allocated instead of queueing a write of its own, and the mirrors are uploaded - one queue write
// per backing GPU buffer - after recording finishes and just before the frame is submitted. A
// queue write is ordered ahead of that submission, which is all a uniform upload needs, and it
// turns a queue write per draw into one per touched backing buffer (two when the ring grew and
// draws recorded before the growth still name the superseded buffer). The staging ring keeps
// queueing immediately: there is no per-draw write to batch there.

using Wg = Maxine.WebGPU;
using WgpuBuffer = Maxine.WebGPU.Buffer;

namespace NFMWorld.Graphics.WebGPU;

internal sealed unsafe class WebGpuDynamicBuffer : IDisposable
{
    private readonly WebGpuGraphicsDevice _device;
    private readonly string _name;
    private readonly Wg.BufferUsage _usage;
    private readonly ulong _alignment;

    private WgpuBuffer* _handle;
    private ulong _capacity;
    private ulong _cursor;

    private readonly bool _deferWrites;

    /// <summary>
    /// The CPU mirrors holding writes not yet uploaded, oldest backing buffer first. A mirror
    /// stays here, with the handle it belongs to, until the frame that wrote it is submitted or
    /// abandoned - a mid-frame growth must not strand the values its earlier draws still read.
    /// </summary>
    private readonly List<PendingStore> _pendingStores = [];

    /// <summary>The mirror of the current backing buffer, retained across frames for reuse.</summary>
    private PendingStore? _currentStore;

    /// <summary>
    /// Bumped whenever the underlying buffer is replaced. A bind group or copy that names the old
    /// handle is stale and has to be rebuilt, so callers cache against this rather than the pointer.
    /// </summary>
    internal int Generation { get; private set; }

    internal WgpuBuffer* Handle => _handle;
    internal ulong Capacity => _capacity;

    internal WebGpuDynamicBuffer(
        WebGpuGraphicsDevice device,
        string name,
        Wg.BufferUsage usage,
        ulong alignment,
        ulong initialCapacity,
        bool deferWrites = false
    )
    {
        _device = device;
        _name = name;
        _usage = usage | Wg.BufferUsage.CopyDst | Wg.BufferUsage.CopySrc;
        _alignment = Math.Max(1, alignment);
        _deferWrites = deferWrites;
        Create(Math.Max(initialCapacity, _alignment));
    }

    /// <summary>
    /// Reserves an aligned region and returns where it starts. Grows the buffer rather than wrapping,
    /// because the region handed out earlier in the frame is still referenced by recorded commands.
    /// </summary>
    /// <param name="alignment">
    /// A stricter alignment than the ring's own, for a region only some copies can use. A texture
    /// copy's buffer offset must be a multiple of that format's texel block size - 16 for
    /// <c>Rgba32f</c> - while the ring itself only guarantees WebGPU's 4-byte copy unit.
    /// </param>
    internal ulong Allocate(int size, int alignment = 0)
    {
        var align = Math.Max(_alignment, (ulong)Math.Max(alignment, 1));
        var length = WebGpuInterop.Align((ulong)Math.Max(size, 1), _alignment);

        // The cursor is only kept a multiple of the ring's own alignment, so a stricter request has
        // to move the start; advancing by a ring-aligned length keeps that invariant for later calls.
        var offset = WebGpuInterop.Align(_cursor, align);

        if (offset + length > _capacity)
        {
            var capacity = Math.Max(_capacity * 2, offset + length);
            Create(capacity);
            offset = 0;
        }

        _cursor = offset + length;

        return offset;
    }

    /// <summary>
    /// Copies CPU data into the region at <paramref name="offset"/>.
    ///
    /// On a deferring ring (the uniform ring) the bytes land in the retained CPU mirror of the
    /// backing buffer that is current <em>now</em> - the handle is captured with the write, so a
    /// growth later in the frame cannot redirect them - and reach the GPU only at
    /// <see cref="FlushWrites"/>. Everywhere else the write is queued immediately, which is what
    /// makes it visible to the submission recorded later in the frame.
    /// </summary>
    internal void Write(ulong offset, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        if (!_deferWrites)
        {
            _device.WriteBuffer(_handle, offset, data);

            return;
        }

        var store = _currentStore
                    ?? throw new InvalidOperationException($"{_name} has no backing buffer to write to.");

        if (offset + (ulong)data.Length > (ulong)store.Data.Length)
        {
            throw new InvalidOperationException(
                $"Writing {data.Length} byte(s) at offset {offset} overruns the {_name}'s "
                + $"{store.Data.Length}-byte CPU mirror - the region was not handed out by Allocate."
            );
        }

        data.CopyTo(store.Data.AsSpan((int)offset));
        store.Length = Math.Max(store.Length, (int)(offset + (ulong)data.Length));

        if (!store.Queued)
        {
            store.Queued = true;
            _pendingStores.Add(store);
        }
    }

    /// <summary>
    /// Uploads every retained mirror in one queue write per backing buffer, oldest first, and
    /// clears the pending set. Called by the command buffer after recording and before its queue
    /// submission, so the writes are ordered ahead of the draws that read them. A superseded
    /// backing buffer's handle is still live here: its deferred release runs only after that
    /// submission, in the device's post-submit flush.
    /// </summary>
    internal void FlushWrites()
    {
        if (!_deferWrites)
            return;

        foreach (var store in _pendingStores)
        {
            if (store.Length > 0)
                _device.WriteBuffer(store.Handle, 0, store.Data.AsSpan(0, store.Length));
        }

        DiscardPendingWrites();
    }

    internal void Reset()
    {
        _cursor = 0;

        // A submitted frame flushed before this runs, so anything still pending belongs to a
        // frame that was abandoned. Dropping it - rather than leaving it for the next submit -
        // is load-bearing when the ring grew mid-frame: abandoning flushes the deferred releases,
        // so a superseded mirror's handle may already be released by the time the next frame
        // flushes, and uploading to it would be a use-after-release.
        if (_deferWrites)
            DiscardPendingWrites();
    }

    /// <summary>
    /// Drops every unflushed mirror without uploading. The current buffer's mirror itself is
    /// retained for the next frame; bytes past the next frame's own writes are never read by a
    /// draw (they are alignment padding between regions, or past a block's declared size), so
    /// they need no clearing here.
    /// </summary>
    private void DiscardPendingWrites()
    {
        foreach (var store in _pendingStores)
        {
            store.Queued = false;
            store.Length = 0;
        }

        _pendingStores.Clear();

        if (_currentStore is not null)
            _currentStore.Length = 0;
    }

    private void Create(ulong capacity)
    {
        var descriptor = new Wg.BufferDescriptor
        {
            Usage = _usage,
            Size = capacity,
            MappedAtCreation = 0,
        };

        var buffer = _device.Api.DeviceCreateBuffer(_device.Device, &descriptor);
        _device.CheckCreated(buffer is not null, $"{_name} ({capacity} byte(s))");

        if (_handle is not null)
        {
            // Not destroyed, and released only after the next submit: commands already recorded in
            // this frame still name the old buffer, and wgpu resolves their ids when the pass ends.
            var previous = _handle;
            _device.DeferDestroy(() => _device.Api.BufferRelease(previous));
        }

        _handle = buffer;
        _capacity = capacity;
        Generation++;

        if (_deferWrites)
        {
            // The superseded mirror stays in _pendingStores with its handle: draws recorded
            // against it still read those bytes, and FlushWrites uploads it at submit, before
            // the deferred release queued above runs. Only a mirror that received writes is
            // queued, so replacing _currentStore here drops nothing unflushed.
            _currentStore = new PendingStore(buffer, checked((int)capacity));
        }
    }

    /// <summary>
    /// The retained CPU mirror of one backing buffer, plus the handle its bytes belong to.
    /// <see cref="Length"/> is the high-water mark of the writes it received: gaps between
    /// regions (alignment padding) upload whatever the mirror already held and are never read.
    /// </summary>
    private sealed class PendingStore
    {
        internal PendingStore(WgpuBuffer* handle, int capacity)
        {
            Handle = handle;
            Data = new byte[capacity];
        }

        internal WgpuBuffer* Handle { get; }

        internal byte[] Data { get; }

        internal int Length;

        internal bool Queued;
    }

    public void Dispose()
    {
        if (_deferWrites)
            DiscardPendingWrites();

        _currentStore = null;

        if (_handle is null)
            return;

        _device.Api.BufferDestroy(_handle);
        _device.Api.BufferRelease(_handle);
        _handle = null;
    }
}
