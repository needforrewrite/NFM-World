using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

public sealed record AdminListRow(string PublicId, string Name, string? Kind, int Count, bool IsPublic);

public sealed class AdminListsModel(ArchiveDbContext db) : ArchivePageModel(db)
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Kind { get; set; }
    [BindProperty] public bool IsPublic { get; set; }

    [TempData] public string? Message { get; set; }

    public IReadOnlyList<AdminListRow> Rows { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();
        if (!IsAdmin)

            return NotFound();

        await LoadAsync();

        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();
        if (!IsAdmin)

            return NotFound();

        if (AssetListRules.NormalizeName(Name) is not { } name)
        {
            Message = $"Enter a name of 1-{AssetListRules.MaxNameLength} characters.";

            return RedirectToPage();
        }

        if (!AssetListRules.TryNormalizeDescription(Description, out var description))
        {
            Message = "The description is too long.";

            return RedirectToPage();
        }

        if (!AssetListRules.TryParseKind(Kind, out var kind))
        {
            Message = "Unknown asset kind.";

            return RedirectToPage();
        }

        var list = new AssetList
        {
            PublicId = AssetListRules.NewPublicId(),
            Name = name,
            Description = description,
            Kind = kind,
            IsPublic = IsPublic
        };

        Db.AssetLists.Add(list);
        await Db.SaveChangesAsync(HttpContext.RequestAborted);

        return RedirectToPage("/Admin/ListEdit", new { publicId = list.PublicId });
    }

    public async Task<IActionResult> OnPostDeleteAsync(string publicId)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();
        if (!IsAdmin)

            return NotFound();

        await Db.AssetLists.Where(list => list.PublicId == publicId).ExecuteDeleteAsync(HttpContext.RequestAborted);
        Message = "List deleted.";

        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        Rows = await Db.AssetLists.AsNoTracking()
            .OrderBy(list => list.Name)
            .Select(list => new AdminListRow(
                    list.PublicId,
                    list.Name,
                    list.Kind != null ? list.Kind.ToString() : null,
                    list.Entries.Count,
                    list.IsPublic
                )
            )
            .ToListAsync(HttpContext.RequestAborted);
    }
}
