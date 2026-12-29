using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Pages;

[RequestSizeLimit(AssetThumbnails.MaxBytes + 4096)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class StageThumbnailModel(
    ArchiveDbContext db,
    ArchiveOptions options,
    FileStorage storage,
    AssetThumbnails thumbnails,
    AssetAnnouncements announcements
) : ArchivePageModel(db)
{
    [BindProperty] public string? Version { get; set; }
    [BindProperty] public IFormFile? Image { get; set; }

    public Asset Stage { get; private set; } = null!;
    public string FrameUrl { get; private set; } = "";
    public bool HasCustomThumbnail => thumbnails.HasCustomStage(Stage);

    internal static bool CanEdit(ArchiveOptions options, User? account, Asset asset)
        => !options.ReadOnly
           && AssetPreview.FrameOrigin(options) is not null
           && asset.Type == AssetType.Stage
           && account is not null
           && (account.IsAdmin || account.Id == asset.OwnerId && !asset.IsTakedown);

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();
        if (!await LoadAsync(id))
            return NotFound();

        FrameUrl = AssetPreview.Url(options, Stage.Type, Stage.ContentHash) + "&thumbnail-editor=1";
        ViewData["Title"] = "Edit stage thumbnail";

        return Page();
    }

    public async Task<IActionResult> OnGetSourceAsync(int id, string version)
    {
        if (!await LoadAsync(id)
            || Stage.ContentHash != version
            || storage.OpenRead(Stage.StoragePath) is not { } source)
            return NotFound();

        return File(source, "application/octet-stream");
    }

    public async Task<IActionResult> OnGetCurrentAsync(int id)
    {
        if (!await LoadAsync(id) || thumbnails.OpenCustomStage(Stage) is not { } image)
            return NotFound();

        return File(image, "image/webp");
    }

    public async Task<IActionResult> OnPostSaveAsync(int id)
    {
        if (!await LoadAsync(id))
            return NotFound();
        if (Version != Stage.ContentHash)
            return StatusCode(409, "This stage changed. Reload the editor and capture it again.");
        if (Image is null || Image.Length is < 30 or > AssetThumbnails.MaxBytes)
            return BadRequest("Capture a WebP thumbnail of at most 64 KB.");

        var ct = HttpContext.RequestAborted;
        var bytes = new byte[Image.Length];
        await using var source = Image.OpenReadStream();
        await source.ReadExactlyAsync(bytes, ct);

        if (!AssetThumbnails.IsCustomStageImage(bytes))
            return BadRequest("The thumbnail must be a 480 × 270 WebP image.");

        if (!await thumbnails.SaveCustomStageAsync(Stage, bytes, ct))
            return StatusCode(409, "The stage file is no longer available.");

        // A stage announced before its thumbnail was ready waits for this.
        await announcements.AnnounceAsync(Stage.Id, ct);

        return new NoContentResult();
    }

    public async Task<IActionResult> OnPostResetAsync(int id)
    {
        if (!await LoadAsync(id))
            return NotFound();
        if (Version != Stage.ContentHash)
            return StatusCode(409, "This stage changed. Reload the editor.");

        thumbnails.ResetCustomStage(Stage);
        if (Stage.IsListed)
            Db.EnqueuePublishedWork(Stage.Id);

        return new NoContentResult();
    }

    private async Task<bool> LoadAsync(int id)
    {
        var account = await ResolveAccountAsync();

        if (account is null)
            return false;

        var asset = await Db.Assets.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, HttpContext.RequestAborted);

        if (asset is null || !CanEdit(options, account, asset))
            return false;

        Stage = asset;

        return true;
    }
}
