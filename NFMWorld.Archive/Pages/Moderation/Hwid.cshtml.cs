using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Moderation;
using NFMWorldLibrary.Multiplayer;

namespace NFMWorld.Archive.Pages.Moderation;

/// <summary>
/// Staff view of one account's hardware fingerprint: every account that shares it and the
/// controls to ban or unban that fingerprint. Administrators apply the ban; moderators can view.
/// </summary>
public sealed class HwidModel(ArchiveDbContext db, HwidService hwids, ModerationService moderation)
    : ArchivePageModel(db)
{
    [BindProperty] public string? Reason { get; set; }

    public Data.User? Target { get; private set; }
    public HwidBan? Ban { get; private set; }
    public IReadOnlyList<Row> Matches { get; private set; } = [];
    public string? Status { get; private set; }
    public bool CanChange => IsAdmin;

    public sealed record Row(
        int Id,
        string Username,
        UserRole Role,
        bool Deleted,
        bool AccountBanned,
        DateTimeOffset? LastSeenAt,
        DateTimeOffset? HwidUpdatedAt
    );

    private async Task<IActionResult?> LoadAsync(int id)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsModerator)
            return NotFound();

        Target = await Db.Users.FirstOrDefaultAsync(u => u.Id == id);

        if (Target is null)
            return NotFound();

        var ct = HttpContext.RequestAborted;
        Ban = Target.Hwid is { Length: > 0 } hwid ? await hwids.FindBanAsync(hwid, ct) : null;
        var users = Target.Hwid is { Length: > 0 } targetHwid
            ? await hwids.MatchingUsersAsync(targetHwid, ct)
            : [];
        var now = DateTimeOffset.UtcNow;
        Matches = users
            .OrderBy(u => u.Id)
            .Select(u => new Row(
                    u.Id,
                    u.Username,
                    u.Role,
                    u.DeletedAt != null,
                    u.IsBanned(now),
                    u.LastSeenAt,
                    u.HwidUpdatedAt
                )
            )
            .ToList();
        ViewData["Title"] = "Hardware " + Target.Username;

        return null;
    }

    public Task<IActionResult> OnGetAsync(int id) => PageAfterLoad(id);

    private async Task<IActionResult> PageAfterLoad(int id)
    {
        var redirect = await LoadAsync(id);

        return redirect ?? (IActionResult)Page();
    }

    public async Task<IActionResult> OnPostBanAsync(int id) => await ApplyAsync(id, ModerationActionKind.HwidBan);

    public async Task<IActionResult> OnPostUnbanAsync(int id) => await ApplyAsync(id, ModerationActionKind.HwidUnban);

    private async Task<IActionResult> ApplyAsync(int id, ModerationActionKind action)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)
            return redirect;
        if (!IsAdmin)
            return NotFound();

        var outcome = await moderation.ApplyAsync(
            Account!,
            new ModerationRequest(action, id, Reason, null, null),
            HttpContext,
            HttpContext.RequestAborted
        );
        Status = outcome.Ok
            ? action == ModerationActionKind.HwidBan ? "Hardware ban applied." : "Hardware ban removed."
            : outcome.Error;
        await LoadAsync(id);

        return Page();
    }
}
