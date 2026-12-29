using System.Threading.Channels;

namespace NFMWorld.Archive;

/// <summary>Published assets whose navigation may need baking. What is dropped is baked at the next start.</summary>
public sealed class StageNavigationQueue
{
    private readonly Channel<int> _jobs = Channel.CreateBounded<int>(new BoundedChannelOptions(1024)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });

    public void Enqueue(int assetId) => _jobs.Writer.TryWrite(assetId);

    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken ct) => _jobs.Reader.ReadAllAsync(ct);
}
