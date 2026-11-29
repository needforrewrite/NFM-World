using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Endpoints;

/// <summary>One administrator-curated set of assets, as the public surfaces and the game see it.</summary>
public sealed record AssetListSummary(
    string PublicId,
    string Name,
    string? Description,
    string? Kind,
    int Count,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string>? ContentHashes
);

public sealed record AssetListAsset(
    int Id,
    string Name,
    string Type,
    string ContentHash,
    long SizeBytes,
    string? Description,
    string? Author
);

public sealed record AssetListDetail(AssetListSummary List, IReadOnlyList<AssetListAsset> Items);

public sealed record AssetListCreate(string? Name, string? Description, string? Kind, bool? IsPublic);

/// <summary>
/// A partial update. An absent field keeps its value; <c>Kind</c> set to an empty string clears
/// the kind, which is why it is a string rather than the enum.
/// </summary>
public sealed record AssetListUpdate(string? Name, string? Description, string? Kind, bool? IsPublic);

/// <summary>
/// Public content lists and their administrator surface.
///
/// A list is addressed by an immutable public id, not by its name: the game pins
/// <c>list:&lt;publicId&gt;</c> in a saved rule preset, and renaming the list must not break it.
/// Only publicly listed assets are ever returned, whatever the list contains, so an upload can
/// be unpublished without deleting its membership.
/// </summary>
public static class ListEndpoints
{
    public static void MapListEndpoints(this WebApplication app)
    {
        var lists = app.MapGroup("/api/lists").RequireCors(CorsPolicies.CrossOrigin);

        // Public: published lists only, optionally filtered by the asset kind they accept.
        lists.MapGet(
            "/",
            async (ArchiveDbContext db, string? kind, bool? include, CancellationToken ct) =>
            {
                if (!AssetListRules.TryParseKind(kind, out var parsed))

                    return Results.BadRequest(new { error = "Unknown asset kind." });

                var publicLists = db.AssetLists.AsNoTracking().Where(list => list.IsPublic);

                if (parsed is { } filter)
                    publicLists = publicLists.Where(list => list.Kind == filter);

                var rows = await publicLists
                    .OrderBy(list => list.Name)
                    .Select(list => new
                    {
                        list.PublicId,
                        list.Name,
                        list.Description,
                        list.Kind,
                        list.UpdatedAt,
                        Count = list.Entries.Count(entry => entry.Asset.IsPublic
                                                            && !entry.Asset.IsTakedown
                                                            && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                                                                || entry.Asset.ReviewStatus
                                                                == AssetReviewStatus.Legacy)
                        )
                    })
                    .ToListAsync(ct);

                IReadOnlyDictionary<string, IReadOnlyList<string>>? hashes = null;

                if (include == true)
                {
                    var rowsWithHashes = await db.AssetListEntries
                        .AsNoTracking()
                        .Where(entry => entry.List.IsPublic
                                        && entry.Asset.IsPublic
                                        && !entry.Asset.IsTakedown
                                        && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                                            || entry.Asset.ReviewStatus == AssetReviewStatus.Legacy)
                        )
                        .OrderBy(entry => entry.ListId)
                        .ThenBy(entry => entry.Position)
                        .ThenBy(entry => entry.Id)
                        .Select(entry => new { entry.List.PublicId, entry.Asset.ContentHash })
                        .ToListAsync(ct);

                    hashes = rowsWithHashes
                        .GroupBy(row => row.PublicId)
                        .ToDictionary(
                            group => group.Key,
                            group => (IReadOnlyList<string>)group.Select(row => row.ContentHash).ToArray()
                        );
                }

                var items = rows.Select(row => new AssetListSummary(
                        row.PublicId,
                        row.Name,
                        row.Description,
                        row.Kind?.ToString(),
                        row.Count,
                        row.UpdatedAt,
                        hashes is not null && hashes.TryGetValue(row.PublicId, out var list) ? list : null
                    )
                ).ToList();

                return Results.Ok(new { items });
            }
        );

        // Public: one published list with its publicly visible members, in curated order.
        lists.MapGet(
            "/{publicId}",
            async (ArchiveDbContext db, string publicId, CancellationToken ct) =>
            {
                var list = await db.AssetLists.AsNoTracking()
                    .FirstOrDefaultAsync(candidate => candidate.PublicId == publicId && candidate.IsPublic, ct);

                if (list is null)

                    return Results.NotFound();

                var entries = await db.AssetListEntries.AsNoTracking()
                    .Where(entry => entry.ListId == list.Id
                                    && entry.Asset.IsPublic
                                    && !entry.Asset.IsTakedown
                                    && (entry.Asset.ReviewStatus == AssetReviewStatus.Verified
                                        || entry.Asset.ReviewStatus == AssetReviewStatus.Legacy)
                    )
                    .OrderBy(entry => entry.Position)
                    .ThenBy(entry => entry.Id)
                    .Select(entry => new AssetListAsset(
                            entry.Asset.Id,
                            entry.Asset.Name,
                            entry.Asset.Type.ToString(),
                            entry.Asset.ContentHash,
                            entry.Asset.SizeBytes,
                            entry.Asset.Description,
                            entry.Asset.Owner != null && entry.Asset.Owner.DeletedAt == null
                                ? entry.Asset.Owner.Username
                                : null
                        )
                    )
                    .ToListAsync(ct);

                var summary = new AssetListSummary(
                    list.PublicId,
                    list.Name,
                    list.Description,
                    list.Kind?.ToString(),
                    entries.Count,
                    list.UpdatedAt,
                    entries.Select(entry => entry.ContentHash).ToArray()
                );

                return Results.Ok(new AssetListDetail(summary, entries));
            }
        );

        // Administrators create and edit lists. 401 is "sign in"; 403 is "not an admin", so a
        // caller can tell the two apart.
        lists.MapPost(
            "/",
            async (ArchiveDbContext db, AssetListCreate request, HttpContext http, CancellationToken ct) =>
            {
                var (_, refusal) = await ResolveAdminAsync(db, http, ct);

                if (refusal is not null)

                    return refusal;

                if (AssetListRules.NormalizeName(request.Name) is not { } name)

                    return Results.BadRequest(new { error = $"Enter a name of 1-{AssetListRules.MaxNameLength} characters." });

                if (!AssetListRules.TryNormalizeDescription(request.Description, out var description))

                    return Results.BadRequest(new { error = "The description is too long." });

                if (!AssetListRules.TryParseKind(request.Kind, out var kind))

                    return Results.BadRequest(new { error = "Unknown asset kind." });

                var list = new AssetList
                {
                    PublicId = AssetListRules.NewPublicId(),
                    Name = name,
                    Description = description,
                    Kind = kind,
                    IsPublic = request.IsPublic ?? false
                };

                db.AssetLists.Add(list);
                await db.SaveChangesAsync(ct);

                return Results.Created(
                    $"/api/lists/{list.PublicId}",
                    new AssetListSummary(
                        list.PublicId,
                        list.Name,
                        list.Description,
                        list.Kind?.ToString(),
                        0,
                        list.UpdatedAt,
                        null
                    )
                );
            }
        );

        lists.MapPatch(
            "/{publicId}",
            async (ArchiveDbContext db, string publicId, AssetListUpdate request, HttpContext http,
                CancellationToken ct) =>
            {
                var (_, refusal) = await ResolveAdminAsync(db, http, ct);

                if (refusal is not null)

                    return refusal;

                var list = await db.AssetLists.FirstOrDefaultAsync(candidate => candidate.PublicId == publicId, ct);

                if (list is null)

                    return Results.NotFound();

                if (request.Name is not null)
                {
                    if (AssetListRules.NormalizeName(request.Name) is not { } name)

                        return Results.BadRequest(
                            new { error = $"Enter a name of 1-{AssetListRules.MaxNameLength} characters." }
                        );
                    list.Name = name;
                }

                if (request.Description is not null)
                {
                    if (!AssetListRules.TryNormalizeDescription(request.Description, out var description))

                        return Results.BadRequest(new { error = "The description is too long." });
                    list.Description = description;
                }

                if (request.Kind is not null)
                {
                    if (!AssetListRules.TryParseKind(request.Kind, out var kind))

                        return Results.BadRequest(new { error = "Unknown asset kind." });

                    // Narrowing the kind would leave members of another kind in a list that no
                    // longer accepts them; refuse instead of silently dropping them.

                    if (kind is { } narrowed
                        && await db.AssetListEntries.AnyAsync(
                            entry => entry.ListId == list.Id && entry.Asset.Type != narrowed,
                            ct
                        ))

                        return Results.BadRequest(new { error = "Remove members of the other kind first." });

                    list.Kind = kind;
                }

                if (request.IsPublic is { } isPublic)
                    list.IsPublic = isPublic;

                list.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);

                return Results.Ok(
                    new AssetListSummary(
                        list.PublicId,
                        list.Name,
                        list.Description,
                        list.Kind?.ToString(),
                        0,
                        list.UpdatedAt,
                        null
                    )
                );
            }
        );

        lists.MapDelete(
            "/{publicId}",
            async (ArchiveDbContext db, string publicId, HttpContext http, CancellationToken ct) =>
            {
                var (_, refusal) = await ResolveAdminAsync(db, http, ct);

                if (refusal is not null)

                    return refusal;

                var deleted = await db.AssetLists
                    .Where(list => list.PublicId == publicId)
                    .ExecuteDeleteAsync(ct);

                return deleted == 0 ? Results.NotFound() : Results.NoContent();
            }
        );

        lists.MapPut(
            "/{publicId}/assets/{assetId:int}",
            async (ArchiveDbContext db, string publicId, int assetId, HttpContext http, CancellationToken ct) =>
            {
                var (_, refusal) = await ResolveAdminAsync(db, http, ct);

                if (refusal is not null)

                    return refusal;

                var list = await db.AssetLists.FirstOrDefaultAsync(candidate => candidate.PublicId == publicId, ct);

                if (list is null)

                    return Results.NotFound();

                var asset = await db.Assets.Listed().FirstOrDefaultAsync(candidate => candidate.Id == assetId, ct);

                if (asset is null)

                    return Results.BadRequest(new { error = "Only a publicly listed asset can join a list." });

                if (list.Kind is { } kind && asset.Type != kind)

                    return Results.BadRequest(new { error = $"This list only accepts {kind} assets." });

                if (await db.AssetListEntries.AnyAsync(
                        entry => entry.ListId == list.Id && entry.AssetId == assetId,
                        ct
                    ))

                    return Results.Ok(new { ok = true });

                var position = await db.AssetListEntries
                    .Where(entry => entry.ListId == list.Id)
                    .Select(entry => (int?)entry.Position)
                    .MaxAsync(ct) ?? -1;

                db.AssetListEntries.Add(
                    new AssetListEntry { ListId = list.Id, AssetId = assetId, Position = position + 1 }
                );
                list.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);

                return Results.Ok(new { ok = true });
            }
        );

        lists.MapDelete(
            "/{publicId}/assets/{assetId:int}",
            async (ArchiveDbContext db, string publicId, int assetId, HttpContext http, CancellationToken ct) =>
            {
                var (_, refusal) = await ResolveAdminAsync(db, http, ct);

                if (refusal is not null)

                    return refusal;

                var list = await db.AssetLists.FirstOrDefaultAsync(candidate => candidate.PublicId == publicId, ct);

                if (list is null)

                    return Results.NotFound();

                var removed = await db.AssetListEntries
                    .Where(entry => entry.ListId == list.Id && entry.AssetId == assetId)
                    .ExecuteDeleteAsync(ct);

                if (removed > 0)
                {
                    list.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                }

                return Results.NoContent();
            }
        );
    }

    private static async Task<(User? Admin, IResult? Refusal)> ResolveAdminAsync(
        ArchiveDbContext db,
        HttpContext http,
        CancellationToken ct
    )
    {
        var user = await http.GetUserAsync(db, ct);

        if (user is null)

            return (null, Results.Unauthorized());

        return user.IsAdmin
            ? (user, null)
            : (null, Results.Json(new { error = "Administrators only." }, statusCode: StatusCodes.Status403Forbidden));
    }
}
