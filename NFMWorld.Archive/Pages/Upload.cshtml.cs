using System.Buffers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Pages;

[RequestSizeLimit(AssetUpload.MaxRequestBytes)]
public sealed class UploadModel(
    ArchiveDbContext db,
    FileStorage storage,
    ValidatorRunner validator,
    ArchiveOptions options
)
    : ArchivePageModel(db)
{
    [BindProperty] public IFormFile? File { get; set; }
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Type { get; set; }
    [BindProperty] public bool IsAiGenerated { get; set; }
    public string? Error { get; private set; }
    public string? Message { get; private set; }
    public int MaxUploadBytes { get; private set; }

    /// <summary>The kinds the publish form offers. Replays are not published here.</summary>
    public IReadOnlyList<string> PublishableTypes { get; } =
        ["Car", "Stage", "StagePiece", "Wheel", "Texture", "Ai"];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        MaxUploadBytes = await ArchiveSettings.ReadUploadLimitBytesAsync(Db, HttpContext.RequestAborted);

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await ResolveAccountAsync() is null)
            return RedirectToLogin();

        MaxUploadBytes = await ArchiveSettings.ReadUploadLimitBytesAsync(Db, HttpContext.RequestAborted);

        if (options.ReadOnly)
        {
            Error = "This archive is not accepting uploads.";

            return Page();
        }

        if (File is null || !AssetKinds.TryParseName(Type, out var kind))
        {
            Error = "Choose a file, a name and a type.";

            return Page();
        }

        // The same helpers the JSON API uses: the form had its own copy of these rules and
        // silently lost the extension check, storing a .txt with no validation at all.

        if (AssetUpload.NormalizeName(Name) is not { } name)
        {
            Error = $"Choose a name of at most {AssetUpload.MaxNameLength} characters.";

            return Page();
        }

        var description = AssetUpload.NormalizeDescription(Description);

        if (AssetUpload.DescriptionTooLong(description))
        {
            Error = $"The description must be at most {AssetUpload.MaxDescriptionLength} characters.";

            return Page();
        }

        if (File.Length > MaxUploadBytes)
        {
            Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            Error = AssetUpload.SizeLimitMessage(MaxUploadBytes);

            return Page();
        }

        var fileName = File.FileName;
        var packAi = kind == AssetKinds.Ai
                     && string.Equals(Path.GetExtension(fileName), ".dll", StringComparison.OrdinalIgnoreCase);

        if (packAi)
            fileName = Path.ChangeExtension(fileName, ".radpack");

        if (AssetUpload.CheckClaim(kind, fileName) is { } claimError)
        {
            Error = claimError;

            return Page();
        }

        await using var source = packAi
            ? await PackAiAsync(File, name, description, HttpContext.RequestAborted)
            : File.OpenReadStream();
        var stored = await AssetUpload.StoreAndValidateAsync(
            storage,
            validator,
            Db,
            source,
            fileName,
            kind,
            MaxUploadBytes,
            HttpContext.RequestAborted
        );

        if (stored.Error is { } validationError)
        {
            Error = validationError;

            return Page();
        }

        var existing = await Db.Assets.FirstOrDefaultAsync(a => a.ContentHash == stored.Hash);

        if (existing is not null)
        {
            if (!existing.IsListed && existing.OwnerId != Account!.Id)
            {
                Error = "These bytes are already in the Archive.";

                return Page();
            }

            if ((byte)existing.Type != kind)
            {
                Error = $"Those bytes are already catalogued as a {AssetKinds.Name((byte)existing.Type)}.";

                return Page();
            }

            if (!existing.IsValidated)
            {
                existing.IsValidated = true;
                await Db.SaveChangesAsync();
            }

            Message = $"Already present as {existing.Name} ({stored.Hash}).";

            return Page();
        }

        var review = await AssetUpload.ReviewStatusForUploadAsync(Db, Account!.Id, HttpContext.RequestAborted);
        var asset = new Asset
        {
            OwnerId = Account!.Id,
            Type = (AssetType)kind,
            Name = name,
            Description = description,
            ContentHash = stored.Hash,
            StoragePath = stored.RelativePath,
            SizeBytes = stored.SizeBytes,
            IsPublic = true,
            IsAiGenerated = IsAiGenerated,
            IsValidated = true,
            ReviewStatus = review
        };
        Db.Assets.Add(asset);
        await Db.SaveChangesAsync();
        await HttpContext.AnnouncePublishedAssetAsync(asset.Id, HttpContext.RequestAborted);

        Message = review == AssetReviewStatus.Pending
            ? "Uploaded and awaiting verification. The file will be listed after staff approve it."
            : $"Uploaded and verified. Content hash: {stored.Hash}";

        return Page();
    }

    /// <summary>Wraps a built AI assembly; the fixed date keeps one assembly at one content hash.</summary>
    private static async Task<Stream> PackAiAsync(IFormFile file, string name, string? description, CancellationToken ct)
    {
        using var assembly = new MemoryStream();
        await file.CopyToAsync(assembly, ct);
        var package = new ArrayBufferWriter<byte>();
        RadpackSerializer.Serialize(
            new RadpackAiPlugin
            {
                Metadata = new RadpackMetadata
                {
                    Name = name,
                    Description = description,
                    CreationDate = DateTimeOffset.UnixEpoch,
                    Type = RadpackType.AiPackage
                },
                Assembly = assembly.ToArray()
            },
            package
        );

        return new MemoryStream(package.WrittenSpan.ToArray(), writable: false);
    }
}
