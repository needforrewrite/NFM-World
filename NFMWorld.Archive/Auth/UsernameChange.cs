using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;

namespace NFMWorld.Archive.Auth;

/// <summary>
/// A player renaming their own account. Staff renames go through <c>ModerationService</c> and
/// neither obey nor consume the cooldown.
/// </summary>
public static class UsernameChange
{
    /// <summary>When the account may next rename itself; null when it may do so now.</summary>
    public static DateTimeOffset? NextChangeAt(User user, ArchiveOptions options, DateTimeOffset now)
        => user.UsernameChangedAt is { } last && last + options.UsernameChangeCooldown is var next && next > now
            ? next
            : null;

    /// <summary>Applies the rename and saves it. Returns the reason it was refused, or null on success.</summary>
    public static async Task<string?> TryChangeAsync(
        ArchiveDbContext db,
        User user,
        string? requested,
        ArchiveOptions options,
        HttpContext http,
        CancellationToken ct
    )
    {
        var now = DateTimeOffset.UtcNow;

        if (NextChangeAt(user, options, now) is { } next)
            return $"You can change your username again on {next:yyyy-MM-dd}.";

        requested = requested?.Trim();

        if (!UsernamePolicy.TryValidate(requested, out var nameError))
            return nameError;

        if (requested == user.Username)
            return "That is already your username.";

        var normalized = UsernamePolicy.Normalize(requested!);

        // A case-only edit normalises to the same value, so it is the account's own and never "taken".
        if (await db.Users.AnyAsync(u => u.UsernameNormalized == normalized && u.Id != user.Id, ct))
            return "That username is taken.";

        var previous = user.Username;
        user.Username = requested!;
        user.UsernameNormalized = normalized;
        user.UsernameChangedAt = now;
        // The audit trail is the history of who held which name.
        AuthEndpoints.Audit(db, user.Id, "username_change", $"{previous} -> {requested}", http);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Lost a race for the name against another account between the check and the write.
            return "That username is taken.";
        }

        return null;
    }
}
