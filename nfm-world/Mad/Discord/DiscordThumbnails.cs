using System.Collections.Concurrent;

namespace NFMWorld.Discord;

/// <summary>
/// Which thumbnail URLs may be shown. An archive URL contains the stage's hash, and the hash of an unlisted
/// stage is what grants access to it, so a URL is only handed out once the archive serves it publicly.
/// </summary>
public sealed class DiscordThumbnails(Func<string, Task<bool>> isPublic)
{
    private const long RetryMs = 5 * 60_000;

    private readonly ConcurrentDictionary<string, (bool Public, long CheckedAt)> _known = new();

    /// <summary>The URL once it is known to be public; null meanwhile, which starts the check.</summary>
    public string? Verified(string? url)
    {
        if (url is null)
            return null;

        var now = System.Environment.TickCount64;

        if (_known.TryGetValue(url, out var known) && (known.Public || now - known.CheckedAt < RetryMs))
            return known.Public ? url : null;

        _known[url] = (false, now);
        _ = CheckAsync(url);

        return null;
    }

    private async Task CheckAsync(string url)
    {
        try
        {
            if (await isPublic(url))
                _known[url] = (true, 0);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Offline: the logo is shown until the next check.
        }
    }
}
