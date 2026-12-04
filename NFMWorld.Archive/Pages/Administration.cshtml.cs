using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed class AdministrationModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    [BindProperty] public int UploadLimitMiB { get; set; }
    [TempData] public string? Message { get; set; }
    public bool CommentsEnabled { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        var settings = await ArchiveSettings.ReadAsync(Db, HttpContext.RequestAborted);
        UploadLimitMiB = settings.UploadLimitMiB;
        CommentsEnabled = settings.CommentsEnabled;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;

        if (UploadLimitMiB is < 1 or > ArchiveSettings.MaxUploadMiB)
            ModelState.AddModelError(
                nameof(UploadLimitMiB),
                $"Enter a whole number between 1 and {ArchiveSettings.MaxUploadMiB} MiB."
            );

        if (!ModelState.IsValid)
        {
            CommentsEnabled = await ArchiveSettings.ReadCommentsEnabledAsync(Db, HttpContext.RequestAborted);

            return Page();
        }

        await Db.Settings.Where(setting => setting.Id == ArchiveSettings.SingletonId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(setting => setting.UploadLimitMiB, UploadLimitMiB),
                HttpContext.RequestAborted
            );

        Message = "Archive settings saved.";

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCommentsAsync(bool? enabled)
    {
        if (await AuthorizeAsync() is { } refusal)
            return refusal;
        if (enabled is not { } value || !ModelState.IsValid)
            return BadRequest();

        await Db.Settings.Where(setting => setting.Id == ArchiveSettings.SingletonId)
            .ExecuteUpdateAsync(
                update => update.SetProperty(setting => setting.CommentsEnabled, value),
                HttpContext.RequestAborted
            );
        Message = value ? "Asset comments enabled." : "Asset comments paused.";

        return RedirectToPage();
    }

    private async Task<IActionResult?> AuthorizeAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        return IsAdmin ? null : NotFound();
    }
}
