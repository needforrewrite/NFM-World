using System.Threading.Channels;

namespace NFMWorld.Archive;

public sealed class ThumbnailQueue
{
    private readonly Channel<int> _jobs = Channel.CreateBounded<int>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });

    public void Enqueue(int assetId) => _jobs.Writer.TryWrite(assetId);

    public bool TryRead(out int assetId) => _jobs.Reader.TryRead(out assetId);

    public async Task WaitAsync(TimeSpan interval, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(interval);

        try
        {
            await _jobs.Reader.WaitToReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
        }
    }
}
