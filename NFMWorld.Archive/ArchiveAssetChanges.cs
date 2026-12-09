using Microsoft.AspNetCore.Http.Features;
using NFMWorld.Archive.Auth;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive;

internal sealed class ArchiveAssetChanges
{
    private TaskCompletionSource _nextChange = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Signal() => Interlocked.Exchange(
        ref _nextChange,
        new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
    ).SetResult();

    public static void MapEndpoint(WebApplication app) => app.MapGet("/assets/changes", StreamAsync);

    private static async Task StreamAsync(
        HttpContext http,
        TrustedServerAuth auth,
        ArchiveAssetChanges changes,
        CancellationToken ct
    )
    {
        if (auth.Verify("GET", "/assets/changes", [], http.Request.Headers.Authorization, out _) is not null)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;

            return;
        }

        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-store, no-transform";
        http.Response.Headers["X-Accel-Buffering"] = "no";

        var pending = Volatile.Read(ref changes._nextChange).Task;
        await SendAsync("data: replacements\n\n");

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(20), ct);
            }
            catch (TimeoutException)
            {
                await SendAsync(": keepalive\n\n");

                continue;
            }

            pending = Volatile.Read(ref changes._nextChange).Task;
            await SendAsync("data: replacements\n\n");
        }

        async Task SendAsync(string message)
        {
            await http.Response.WriteAsync(message, ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }
}

internal static class ArchiveAssetChangeSignals
{
    public static void SignalPublishedAsset(this HttpContext http, Asset asset)
    {
        if (asset.IsListed && asset.Type is AssetType.Car or AssetType.Stage)
            http.RequestServices.GetRequiredService<ArchiveAssetChanges>().Signal();
    }

    /// <summary>
    /// Posts the upload to the Discord webhook the first time it is publicly listed. A no-op when
    /// no webhook is configured or the row has already been announced.
    /// </summary>
    public static Task AnnouncePublishedAssetAsync(this HttpContext http, int assetId, CancellationToken ct)
        => http.RequestServices.GetRequiredService<AssetAnnouncements>().AnnounceAsync(assetId, ct);
}
