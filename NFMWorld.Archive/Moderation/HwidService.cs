using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Anticheat;

namespace NFMWorld.Archive.Moderation;

/// <summary>Validation and the indexed CPU prefix of a hardware fingerprint.</summary>
public static class HwidPolicy
{
    public const int MaxLength = 128;
    public const int CpuLength = 6;

    /// <summary>Accepts the guard's Base64Url blocks and keeps the value canonical for storage.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();

        if (trimmed.Length is < 1 or > MaxLength)
            return null;

        foreach (var c in trimmed)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                return null;

        return trimmed;
    }

    /// <summary>
    /// The first block is the CPU; its Base64Url form is six characters because four bytes encode
    /// to six characters with the trailing four bits zero. Candidates must share it.
    /// </summary>
    public static string? Cpu(string? hwid)
        => hwid is { Length: >= CpuLength } ? hwid[..CpuLength] : hwid;
}

/// <summary>
/// Stores reported fingerprints and matches them with the server guard's fuzzy matcher. Without a
/// guard module (development or an unofficial server) fingerprints match exactly.
/// </summary>
public sealed class HwidService(ArchiveDbContext db, IServerAnticheat guard)
{
    public bool Matches(string? stored, string? current)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(current))
            return false;

        return guard.Available ? guard.MatchHwid(stored, current) : stored == current;
    }

    public void Record(User user, string normalized)
    {
        user.Hwid = normalized;
        user.HwidCpu = HwidPolicy.Cpu(normalized);
        user.HwidUpdatedAt = DateTimeOffset.UtcNow;
    }

    public async Task<HwidBan?> FindBanAsync(string? hwid, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(hwid))
            return null;

        var cpu = HwidPolicy.Cpu(hwid);

        if (cpu is null)
            return null;

        var candidates = await db.HwidBans.Where(b => b.HwidCpu == cpu).ToListAsync(ct);

        return candidates.FirstOrDefault(b => Matches(b.Hwid, hwid));
    }

    public async Task<List<User>> MatchingUsersAsync(string? hwid, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(hwid))
            return [];

        var cpu = HwidPolicy.Cpu(hwid);

        if (cpu is null)
            return [];

        var candidates = await db.Users.Where(u => u.Hwid != null && u.HwidCpu == cpu).ToListAsync(ct);

        return [.. candidates.Where(u => Matches(hwid, u.Hwid))];
    }

    /// <summary>Bumps every matching account so a live lobby notices a hardware ban change.</summary>
    public async Task BumpMatchingAsync(string? hwid, CancellationToken ct)
    {
        foreach (var user in await MatchingUsersAsync(hwid, ct))
            user.ModerationRevision++;
    }

    /// <summary>Removes every ban that matches the fingerprint; returns how many rows went.</summary>
    public async Task<int> RemoveBansAsync(string? hwid, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(hwid))
            return 0;

        var cpu = HwidPolicy.Cpu(hwid);

        if (cpu is null)
            return 0;

        var candidates = await db.HwidBans.Where(b => b.HwidCpu == cpu).ToListAsync(ct);
        var matches = candidates.Where(b => Matches(b.Hwid, hwid)).ToList();
        db.HwidBans.RemoveRange(matches);

        return matches.Count;
    }
}
