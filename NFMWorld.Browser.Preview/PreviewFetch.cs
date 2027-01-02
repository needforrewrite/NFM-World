using System.Collections.Concurrent;
using System.Runtime.InteropServices.JavaScript;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Browser.Preview;

/// <summary>
/// Downloads an archive asset through the page's <c>fetch</c>. The page can start the request
/// before the runtime has finished loading and hand the bytes over when the game asks, which a
/// managed <c>HttpClient</c> could not do - and which is also why this head carries no
/// <c>System.Net.Http</c>.
/// </summary>
public static partial class PreviewFetch
{
    private sealed class PendingRequest(int maxBytes)
    {
        public TaskCompletionSource<byte[]> Request { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MaxBytes { get; } = maxBytes;
        public CancellationTokenRegistration Registration { get; set; }
    }

    private static readonly ConcurrentDictionary<int, PendingRequest> Pending = new();
    private static int _nextId;

    /// <summary>Asks the page to fetch <c>{archive}/{path}</c>; answered through <see cref="Complete"/>.</summary>
    [JSImport("start", "fetch.js")]
    private static partial void Start(int id, string path, string archive, int maxBytes);

    [JSImport("cancel", "fetch.js")]
    private static partial void Cancel(int id);

    /// <summary>Called by the page when request <paramref name="id"/> finishes. A null body is a failure.</summary>
    [JSExport]
    public static void Complete(int id, byte[]? data, int status)
    {
        if (!Pending.TryRemove(id, out var pending))
            return;

        pending.Registration.Dispose();

        if (data is null)
            pending.Request.TrySetException(new InvalidDataException($"The archive answered {status}."));
        else if (data.Length > pending.MaxBytes)
            pending.Request.TrySetException(new InvalidDataException("The downloaded file is larger than the allowed limit."));
        else
            pending.Request.TrySetResult(data);
    }

    /// <summary>
    /// The bytes at <paramref name="path"/>, from <paramref name="archiveUrl"/> or the archive this
    /// build was baked against.
    /// </summary>
    public static Task<byte[]> DownloadAsync(string path, string? archiveUrl, CancellationToken cancellation)
    {
        var maxBytes = path.StartsWith("tt/replay/", StringComparison.Ordinal)
            ? RadpackLimits.MaxTimeTrialBytes
            : RadpackLimits.MaxCompressedBytes + RadpackCipher.Overhead;
        var id = Interlocked.Increment(ref _nextId);
        var pending = new PendingRequest(maxBytes);
        Pending[id] = pending;

        pending.Registration = cancellation.Register(() =>
            {
                if (Pending.TryRemove(id, out var abandoned))
                {
                    abandoned.Request.TrySetCanceled(cancellation);
                    abandoned.Registration.Unregister();
                    Cancel(id);
                }
            }
        );

        if (!Pending.ContainsKey(id))
            return pending.Request.Task;

        try
        {
            Start(id, path, archiveUrl ?? NFMWorld.Gameplay.ArchiveEndpoint.Url, maxBytes);
        }
        catch
        {
            if (Pending.TryRemove(id, out var removed))
                removed.Registration.Dispose();

            throw;
        }

        return pending.Request.Task;
    }
}
