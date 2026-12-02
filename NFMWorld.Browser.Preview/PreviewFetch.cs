#nullable enable

using System.Collections.Concurrent;
using System.Runtime.InteropServices.JavaScript;

namespace NFMWorld.Browser.Preview;

/// <summary>
/// Downloads an archive asset through the page's <c>fetch</c>. The page can start the request
/// before the runtime has finished loading and hand the bytes over when the game asks, which a
/// managed <c>HttpClient</c> could not do - and which is also why this head carries no
/// <c>System.Net.Http</c>.
/// </summary>
public static partial class PreviewFetch
{
    private static readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> Pending = new();
    private static int _nextId;

    /// <summary>Asks the page to fetch <c>{archive}/assets/{hash}</c>; answered through <see cref="Complete"/>.</summary>
    [JSImport("start", "fetch.js")]
    private static partial void Start(int id, string hash, string archive);

    /// <summary>Called by the page when request <paramref name="id"/> finishes. A null body is a failure.</summary>
    [JSExport]
    public static void Complete(int id, byte[]? data, int status)
    {
        if (!Pending.TryRemove(id, out var request))

            return;

        if (data is null)
            request.TrySetException(new InvalidDataException($"The archive answered {status}."));
        else
            request.TrySetResult(data);
    }

    /// <summary>
    /// The bytes of <paramref name="hash"/>, from <paramref name="archiveUrl"/> or the archive this
    /// build was baked against.
    /// </summary>
    public static Task<byte[]> DownloadAsync(string hash, string? archiveUrl, CancellationToken cancellation)
    {
        var id = Interlocked.Increment(ref _nextId);
        var request = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending[id] = request;

        cancellation.Register(() =>
            {
                if (Pending.TryRemove(id, out var abandoned))
                    abandoned.TrySetCanceled(cancellation);
            }
        );

        Start(id, hash, archiveUrl ?? NFMWorld.Gameplay.ArchiveEndpoint.Url);

        return request.Task;
    }
}
