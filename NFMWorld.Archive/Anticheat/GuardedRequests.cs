using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Archive.Anticheat;

/// <summary>
/// Checks that a request came from an official build. Each proof answers a challenge that is valid once,
/// for a minute. An Archive without a guard module lets every build through.
/// </summary>
public sealed class GuardedRequests(IServerAnticheat guard, TimeProvider clock, ILogger<GuardedRequests> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private const int MaxChallenges = 100_000;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _challenges = new();
    private long _nextSweepTicks;

    public bool Verifies => guard.Available;

    public byte[]? OpenReplay(ReadOnlySpan<byte> data) => guard.OpenReplay(data);

    /// <summary>A new challenge, or null when none is needed.</summary>
    public string? Issue()
    {
        if (!Verifies)
            return null;

        var now = clock.GetUtcNow();
        var due = Interlocked.Read(ref _nextSweepTicks);

        if (now.UtcTicks >= due || _challenges.Count >= MaxChallenges)
        {
            Interlocked.Exchange(ref _nextSweepTicks, now.Add(Lifetime).UtcTicks);
            foreach (var (old, expires) in _challenges)
                if (expires <= now)
                    _challenges.TryRemove(old, out _);
        }

        var nonce = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(ProofMessage.NonceSize));
        if (_challenges.Count < MaxChallenges)
            _challenges[nonce] = now.Add(Lifetime);

        return nonce;
    }

    /// <summary>Why the request is refused, or null when it may go on.</summary>
    public string? Check(HttpRequest request, User user, string purpose, params ReadOnlySpan<string> fields)
    {
        if (!Verifies)
            return null;

        if (!GuardHeader.TryParse(
            request.Headers[GuardHeader.Name],
            out var buildId,
            out var nonce,
            out var flags,
            out var proof
        ))
            return "Ranked times need an official build of NFM World.";

        if (!_challenges.TryRemove(Base64Url.EncodeToString(nonce), out var expires) || expires <= clock.GetUtcNow())
            return "The anti-cheat check expired. Try again.";

        if (!guard.Verify(buildId, purpose, ProofMessage.Request(nonce, flags, fields), proof))
        {
            logger.LogWarning(
                "Anti-cheat proof of {User} for {Purpose} was refused (build {Build})",
                user.Username,
                purpose,
                buildId
            );

            return "Anti-cheat check failed: this build does not match the server. Update the game and try again.";
        }

        var found = (GuardFlags)flags;

        if (found != GuardFlags.None)
            logger.LogWarning("Anti-cheat note for {User} on {Purpose}: {Flags}", user.Username, purpose, found);

        return found.IsBlocking() ? $"Anti-cheat check failed: {found.Describe()}." : null;
    }
}
