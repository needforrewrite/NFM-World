using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Endpoints;

namespace NFMWorld.Archive.Pages;

public sealed class AdminCosmeticEditModel(ArchiveDbContext db, ArchiveOptions options) : ArchivePageModel(db)
{
    [BindProperty] public CosmeticForm Form { get; set; } = new();
    [TempData] public string? Message { get; set; }

    public string Title { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!IsAdmin
            || await Db.CosmeticItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, HttpContext.RequestAborted)
                is not { } item)
            return NotFound();

        Form = CosmeticForm.From(item);
        Title = item.Name;
        await LoadOptionsAsync();

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        var ct = HttpContext.RequestAborted;

        if (!IsAdmin || await Db.CosmeticItems.FirstOrDefaultAsync(i => i.Id == id, ct) is not { } item)
            return NotFound();
        if (!ModelState.IsValid)
            return BadRequest();

        Title = item.Name;

        if (await Form.ApplyAsync(item, Db, ct) is { } error)
        {
            Message = error;
            await LoadOptionsAsync();

            return Page();
        }

        AuthEndpoints.Audit(
            Db,
            Account!.Id,
            "cosmetic_updated",
            $"item={item.Id}; {item.Name}; enabled={item.Enabled}",
            HttpContext
        );
        await Db.SaveChangesAsync(ct);
        Message = "Saved.";

        return RedirectToPage(new { id });
    }

    private async Task LoadOptionsAsync()
        => ViewData[CosmeticFormOptions.ViewDataKey] =
            await CosmeticFormOptions.LoadAsync(Db, options, HttpContext.RequestAborted);
}
