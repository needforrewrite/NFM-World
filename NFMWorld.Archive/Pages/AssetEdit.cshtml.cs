using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Buffers;
using System.Text;
using NFMWorldLibrary.Rad;
using NFMWorld.Archive.Cache;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Moderation;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Pages;

/// <summary>
/// The owner's edit surface for one upload: metadata, visibility, a replacement file and deletion.
///
/// Every rule here is the JSON API's rule (see <see cref="AssetUpload"/>), because the game edits
/// the same rows through <c>PATCH /assets/{id}</c> and <c>PUT /assets/{id}/content</c>; a rule that
/// lives on only one of the two surfaces is a rule that can be bypassed from the other.
/// </summary>
[RequestSizeLimit(AssetUpload.MaxRequestBytes)]
public sealed class AssetEditModel(
    ArchiveDbContext db,
    FileStorage storage,
    ValidatorRunner validator,
    ArchiveOptions options
)
    : ArchivePageModel(db)
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public bool IsPublic { get; set; }
    [BindProperty] public bool IsTakedown { get; set; }
    [BindProperty] public bool IsAiGenerated { get; set; }
    [BindProperty] public string? TransferUsername { get; set; }
    [BindProperty] public IFormFile? Replacement { get; set; }
    [BindProperty] public string? StatsVersion { get; set; }
    [BindProperty] public Dictionary<string, string?> StatsValues { get; set; } = [];

    public bool CanEditStats => IsModerator && !options.ReadOnly && Asset is { Type: AssetType.Car, IsListed: true };

    public bool CanEditThumbnail => Asset is { } asset && StageThumbnailModel.CanEdit(options, Account, asset);

    public Asset? Asset { get; private set; }
    public string? Error { get; private set; }
    public string? Message { get; private set; }
    public int MaxUploadBytes { get; private set; }

    /// <summary>True for the owner and for an administrator; anyone else never sees the page.</summary>
    public bool IsOwner { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;

        Name = Asset!.Name;
        Description = Asset.Description;
        IsPublic = Asset.IsPublic;
        IsTakedown = Asset.IsTakedown;
        IsAiGenerated = Asset.IsAiGenerated;

        if (CanEditStats)
        {
            try
            {
                var package = await ReadCarAsync();
                foreach (var field in PublishedCarStats.Groups.SelectMany(group => group.Fields))
                    StatsValues[field.Key] = field.Read(package.Rad.Stats);
                StatsVersion = Asset.ContentHash;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
            {
                Error = "The stored car could not be opened for stat editing.";
            }
        }

        return Page();
    }

    public async Task<IActionResult> OnPostUpdateAsync(int id)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;

        if (options.ReadOnly)

            return Refuse("This archive is not accepting changes.");

        if (AssetUpload.NormalizeName(Name) is not { } name)

            return Refuse($"Choose a name of at most {AssetUpload.MaxNameLength} characters.");

        var description = AssetUpload.NormalizeDescription(Description);

        if (AssetUpload.DescriptionTooLong(description))

            return Refuse($"The description must be at most {AssetUpload.MaxDescriptionLength} characters.");

        // A non-owner moderator may only take a row down or restore it; an admin may change
        // everything, which is the "full CRUD" the role is meant to have.

        if (!IsOwner && !Account!.IsAdmin)
        {
            Asset!.IsTakedown = IsTakedown;
            await Db.SaveChangesAsync();
            await HttpContext.PurgeAssetsAsync([Asset.ContentHash]);

            return Redirect($"/asset/{Asset.Id}");
        }

        Asset!.Name = name;
        Asset.Description = description;
        Asset.IsPublic = IsPublic;
        Asset.IsAiGenerated = IsAiGenerated;

        // Takedown is moderation, not an owner's choice: a hidden-by-moderation asset must not
        // come back just because its author resubmitted the form.
        if (Account!.IsAdmin)
            Asset.IsTakedown = IsTakedown;
        await Db.SaveChangesAsync();
        // The download's Content-Disposition carries the name, and the edge holds the old copy.
        await HttpContext.PurgeAssetsAsync([Asset.ContentHash]);

        return Redirect($"/asset/{Asset.Id}");
    }

    public async Task<IActionResult> OnPostReplaceAsync(int id)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;

        if (options.ReadOnly)

            return Refuse("This archive is not accepting changes.");

        if (!IsOwner)

            return Refuse("Only the author can replace an upload's file.");

        if (Replacement is null)

            return Refuse("Choose a file.");

        if (Replacement.Length > MaxUploadBytes)
        {
            Response.StatusCode = StatusCodes.Status413PayloadTooLarge;

            return Refuse(AssetUpload.SizeLimitMessage(MaxUploadBytes));
        }

        var kind = (byte)Asset!.Type;

        if (AssetUpload.CheckClaim(kind, Replacement.FileName) is { } claimError)

            return Refuse(claimError);

        await using var source = Replacement.OpenReadStream();

        return await SaveReplacementAsync(source, kind, statsEdit: false);
    }

    public async Task<IActionResult> OnPostStatsAsync(int id)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;
        if (!CanEditStats)

            return NotFound();
        if (StatsVersion != Asset!.ContentHash)

            return Refuse("The published car has changed. Reload before editing its stats.");

        RadpackRad3d package;

        try
        {
            package = await ReadCarAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            return Refuse("The stored car could not be opened for stat editing.");
        }

        var original = package.Rad.Stats;
        var updated = original;
        var fields = PublishedCarStats.Groups.SelectMany(group => group.Fields);
        foreach (var field in fields)
            StatsValues.TryAdd(field.Key, field.Read(original));

        foreach (var field in fields)
        {
            var value = StatsValues[field.Key]?.Trim() ?? "";

            if (value == field.Read(original).Trim())

                continue;

            try
            {
                updated = field.Apply(updated, value);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                return Refuse($"{field.Label} ({field.Key}) has an invalid value.");
            }
        }

        if (updated == original)

            return Redirect($"/asset/{Asset.Id}/edit");

        package.Rad.Stats = updated;
        var buffer = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(package, buffer);

        if (buffer.WrittenCount > MaxUploadBytes)

            return Refuse(AssetUpload.SizeLimitMessage(MaxUploadBytes));
        await using var source = new MemoryStream(buffer.WrittenMemory.ToArray(), writable: false);

        return await SaveReplacementAsync(source, (byte)Asset.Type, statsEdit: true);
    }

    private async Task<RadpackRad3d> ReadCarAsync()
    {
        var asset = Asset!;
        await using var source = storage.OpenRead(asset.StoragePath) ?? throw new FileNotFoundException();

        if (source.Length > RadpackLimits.MaxCompressedBytes)

            throw new InvalidDataException("The stored car exceeds the package size limit.");

        var bytes = new byte[(int)source.Length];
        await source.ReadExactlyAsync(bytes, HttpContext.RequestAborted);

        if (bytes.AsSpan().StartsWith("RAD"u8))
        {
            return RadpackReader.Read(
                bytes,
                asset.Name,
                RadpackType.Car,
                RadpackLimits.MaxCompressedBytes,
                RadpackLimits.MaxDecompressedBytes
            ) as RadpackRad3d
                   ?? throw new InvalidDataException();
        }

        using var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);

        return new RadpackRad3d
        {
            Metadata = new RadpackMetadata { Type = RadpackType.Car, Name = asset.Name, CreationDate = asset.CreatedAt },
            Rad = RadParser.ParseRad(await reader.ReadToEndAsync(HttpContext.RequestAborted), asset.Name)
        };
    }

    private async Task<IActionResult> SaveReplacementAsync(Stream source, byte kind, bool statsEdit)
    {
        var asset = Asset!;
        var stored = await AssetUpload.StoreAndValidateReplacementAsync(
            storage,
            validator,
            Db,
            source,
            kind,
            MaxUploadBytes,
            HttpContext.RequestAborted
        );

        if (stored.Error is { } validationError)

            return Refuse(validationError);

        if (string.Equals(stored.Hash, asset.ContentHash, StringComparison.Ordinal))
        {
            Message = "Those are the bytes already published; nothing changed.";

            return Page();
        }

        var other = await Db.Assets.FirstOrDefaultAsync(
            a => a.ContentHash == stored.Hash && a.Id != asset.Id,
            HttpContext.RequestAborted
        );

        if (other is not null)

            return Refuse(other.IsListed || other.OwnerId == Account!.Id
                ? $"Those bytes are already uploaded as \"{other.Name}\"."
                : "These bytes are already in the Archive.");

        // A published, content-locked asset keeps its current bytes; the replacement waits as a
        // pending version until staff verify it.
        if (!statsEdit && asset.IsContentLocked && asset.IsListed)
        {
            if (await AssetUpload.StagePendingReplacementAsync(
                Db,
                storage,
                asset,
                stored,
                HttpContext.RequestAborted
            ) is { } stageError)

                return Refuse(stageError);

            Message = "The replacement is awaiting verification. The published version is unchanged until staff approve it.";

            return Page();
        }

        var previousPath = asset.StoragePath;
        var previousHash = asset.ContentHash;
        var review = asset.ReviewStatus;
        // Unlocking while a version was staged means this direct replacement wins.
        var stalePending = AssetUpload.DiscardPendingVersion(Db, asset);

        if (statsEdit)
        {
            var updatedAt = DateTimeOffset.UtcNow;
            var affected = await Db.Assets.Where(row => row.Id == asset.Id
                                                        && row.ContentHash == previousHash
                                                        && row.IsPublic
                                                        && !row.IsTakedown
                                                        && (row.ReviewStatus == AssetReviewStatus.Verified
                                                            || row.ReviewStatus
                                                            == AssetReviewStatus.Legacy)
            )
                .ExecuteUpdateAsync(
                    set => set.SetProperty(row => row.ContentHash, stored.Hash)
                        .SetProperty(row => row.StoragePath, stored.RelativePath)
                        .SetProperty(row => row.SizeBytes, stored.SizeBytes)
                        .SetProperty(row => row.UpdatedAt, updatedAt)
                        .SetProperty(row => row.IsValidated, true),
                    HttpContext.RequestAborted
                );

            if (affected == 0)
            {
                await storage.DeleteIfUnreferencedAsync(stored.RelativePath, Db, HttpContext.RequestAborted);

                return Refuse("The published car has changed. Reload before editing its stats.");
            }

            if (stalePending is not null)
            {
                await Db.SaveChangesAsync();
                await storage.DeleteIfUnreferencedAsync(stalePending, Db, HttpContext.RequestAborted);
            }

            Db.EnqueueThumbnail(asset.Id);
        }
        else
        {
            asset.ContentHash = stored.Hash;
            asset.StoragePath = stored.RelativePath;
            asset.SizeBytes = stored.SizeBytes;
            asset.IsValidated = true;
            // A locked asset with no published version is rewritten in place, but still needs review.
            review = asset.IsContentLocked
                ? AssetReviewStatus.Pending
                : await AssetUpload.ReviewStatusForUploadAsync(Db, Account!.Id, HttpContext.RequestAborted);
            AssetUpload.SetReplacementReview(Db, asset, review);
            await Db.SaveChangesAsync();
        }

        await storage.DeleteIfUnreferencedAsync(previousPath, Db, HttpContext.RequestAborted);

        if (!statsEdit && stalePending is not null)
            await storage.DeleteIfUnreferencedAsync(stalePending, Db, HttpContext.RequestAborted);

        await TimeTrialInvalidation.InvalidateForAssetAsync(Db, previousHash, HttpContext.RequestAborted);
        await HttpContext.PurgeAssetsAsync([previousHash]);

        if (statsEdit)

            return Redirect($"/asset/{asset.Id}");

        Message = review == AssetReviewStatus.Pending
            ? "The replacement is awaiting verification. Time trials recorded against the old file no longer rank."
            : "The file was replaced. Time trials recorded against the old file no longer rank.";

        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;

        if (options.ReadOnly)

            return Refuse("This archive is not accepting changes.");

        if (Asset!.IsContentLocked && !Account!.IsAdmin)

            return Refuse("This upload is content-locked; only an administrator may delete it.");

        var path = Asset.StoragePath;
        var hash = Asset.ContentHash;
        var pendingPath = Asset.PendingVersion?.StoragePath;
        Db.Assets.Remove(Asset);
        await Db.SaveChangesAsync();

        await storage.DeleteIfUnreferencedAsync(path, Db, HttpContext.RequestAborted);

        if (pendingPath is not null)
            await storage.DeleteIfUnreferencedAsync(pendingPath, Db, HttpContext.RequestAborted);
        await TimeTrialInvalidation.InvalidateForAssetAsync(Db, hash, HttpContext.RequestAborted);
        await HttpContext.PurgeAssetsAsync([hash]);

        return Redirect("/");
    }

    public Task<IActionResult> OnPostLockAsync(int id) => SetContentLockAsync(id, locked: true);

    public Task<IActionResult> OnPostUnlockAsync(int id) => SetContentLockAsync(id, locked: false);

    private async Task<IActionResult> SetContentLockAsync(int id, bool locked)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;

        if (options.ReadOnly)

            return Refuse("This archive is not accepting changes.");

        if (!Account!.IsAdmin)

            return Refuse("Only an administrator may change a content lock.");

        await AssetModeration.SetContentLockAsync(Db, Asset!, locked, Account, HttpContext.RequestAborted);

        return Redirect($"/asset/{id}/edit");
    }

    public async Task<IActionResult> OnPostTransferAsync(int id)
    {
        var redirect = await LoadAsync(id);

        if (redirect is not null)

            return redirect;

        if (options.ReadOnly)

            return Refuse("This archive is not accepting changes.");

        if (!Account!.IsAdmin)

            return Refuse("Only an administrator may transfer an upload.");

        if (await AssetModeration.TransferAsync(Db, Asset!, TransferUsername, Account, HttpContext.RequestAborted)
            is { } error)

            return Refuse(error);

        return Redirect($"/asset/{id}");
    }

    /// <summary>Loads the row and proves the viewer may edit it; null when the page can render.</summary>
    private async Task<IActionResult?> LoadAsync(int id)
    {
        if (await ResolveAccountAsync() is null)

            return RedirectToLogin();

        // Deliberately not the public visibility rule: an owner must be able to reach a row they
        // have hidden, and a moderator a row they have taken down.
        Asset = await Db.Assets.Include(a => a.Owner).Include(a => a.PendingVersion)
            .FirstOrDefaultAsync(a => a.Id == id);

        if (Asset is null)

            return NotFound();

        IsOwner = Asset.OwnerId == Account!.Id;

        if (!IsOwner && !Account.IsModerator)

            return NotFound();

        MaxUploadBytes = await ArchiveSettings.ReadUploadLimitBytesAsync(Db, HttpContext.RequestAborted);
        ViewData["Title"] = "Edit " + Asset.Name;

        return null;
    }

    private IActionResult Refuse(string message)
    {
        Error = message;
        Name = Asset!.Name;
        Description = Asset.Description;
        IsPublic = Asset.IsPublic;
        IsTakedown = Asset.IsTakedown;
        IsAiGenerated = Asset.IsAiGenerated;

        return Page();
    }

    public static string FormatSize(long bytes) => AssetDetailModel.FormatSize(bytes);
}
