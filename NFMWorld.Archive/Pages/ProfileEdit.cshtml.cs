using Microsoft.AspNetCore.Mvc;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

/// <summary>The signed-in account's public profile: bio and avatar.</summary>
[RequestSizeLimit(AssetSocial.MaxAvatarBytes + 64 * 1024)]
public sealed class ProfileEditModel(ArchiveDbContext db, FileStorage storage, ArchiveOptions options)
    : ArchivePageModel(db)
{
    [BindProperty] public string? Bio { get; set; }
    [BindProperty] public IFormFile? Avatar { get; set; }
    [BindProperty] public bool RemoveAvatar { get; set; }

    public string? Error { get; private set; }
    public string? Message { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        Bio = Account!.Bio;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        if (options.ReadOnly)
        {
            Error = "This archive is not accepting changes.";

            return Page();
        }

        var previousAvatarPath = Account!.AvatarStoragePath;
        var bio = Bio?.Trim();

        if (bio is { Length: > AssetSocial.MaxBioLength })
        {
            Error = $"The bio must be at most {AssetSocial.MaxBioLength} characters.";

            return Page();
        }

        if (Avatar is { Length: > 0 })
        {
            if (Avatar.Length > AssetSocial.MaxAvatarBytes)
            {
                Error = $"The avatar must be at most {AssetSocial.MaxAvatarBytes / (1024 * 1024)} MB.";

                return Page();
            }

            var bytes = new byte[Avatar.Length];
            await using (var source = Avatar.OpenReadStream())
                await source.ReadExactlyAsync(bytes, HttpContext.RequestAborted);

            if (AssetSocial.AvatarContentType(bytes) is not { } contentType)
            {
                Error = "Choose a PNG, JPEG or WebP image.";

                return Page();
            }

            var stored = await storage.PutAsync(bytes, HttpContext.RequestAborted);
            Account!.AvatarHash = stored.Hash;
            Account.AvatarStoragePath = stored.RelativePath;
            Account.AvatarContentType = contentType;
            Account.AvatarUpdatedAt = DateTimeOffset.UtcNow;
            RemoveAvatar = false;
        }

        if (RemoveAvatar)
        {
            Account!.AvatarHash = null;
            Account.AvatarStoragePath = null;
            Account.AvatarContentType = null;
            Account.AvatarUpdatedAt = null;
        }

        Account!.Bio = string.IsNullOrWhiteSpace(bio) ? null : bio;
        await Db.SaveChangesAsync();

        if (previousAvatarPath is not null && previousAvatarPath != Account.AvatarStoragePath)
            await storage.DeleteIfUnreferencedAsync(previousAvatarPath, Db, HttpContext.RequestAborted);

        return Redirect($"/profile/{Account.Id}");
    }
}
