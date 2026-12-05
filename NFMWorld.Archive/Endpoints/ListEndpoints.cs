using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Data;
using NFMWorldLibrary.Content;

namespace NFMWorld.Archive.Endpoints;

/// <summary>One administrator-curated set of assets, as the public surfaces and the game see it.</summary>
public sealed record AssetListSummary(
    string PublicId,
    string Name,
    string? Description,
    string? Kind,
    int Count,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string>? ContentHashes,
    IReadOnlyList<ArchiveListReference>? Members = null
);

public sealed record AssetListDetail(AssetListSummary List, IReadOnlyList<PublicListMember> Items);

public sealed record AssetListCreate(string? Name, string? Description, string? Kind, bool? IsPublic);

/// <summary>
/// A partial update. An absent field keeps its value; <c>Kind</c> set to an empty string clears
/// the kind, which is why it is a string rather than the enum.
/// </summary>
public sealed record AssetListUpdate(string? Name, string? Description, string? Kind, bool? IsPublic);

public sealed record AssetListStageUpdate(int? LapCount, bool DisableSpecialStageProperties);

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

                var publicMembers = db.AssetListEntries.PublicMembers();
                var rows = await publicLists
                    .OrderBy(list => list.Name)
                    .Select(list => new
                    {
                        list.PublicId,
                        list.Name,
                        list.Description,
                        list.Kind,
                        list.UpdatedAt,
                        Count = publicMembers.Count(entry => entry.ListId == list.Id)
                    })
                    .ToListAsync(ct);

                var members = new Dictionary<string, ArchiveListReference[]>(StringComparer.Ordinal);

                if (include == true)
                {
                    var rowsWithHashes = await publicMembers
                        .AsNoTracking()
                        .Where(entry => entry.List.IsPublic)
                        .OrderBy(entry => entry.ListId)
                        .ThenBy(entry => entry.Position)
                        .ThenBy(entry => entry.Id)
                        .Select(entry => new
                        {
                            entry.List.PublicId,
                            ContentHash = entry.StockHash ?? entry.Asset!.ContentHash,
                            StockGameId = entry.StockAsset != null ? entry.StockAsset.GameId : null,
                            entry.LapCount,
                            entry.DisableSpecialStageProperties
                        })
                        .ToListAsync(ct);

                    foreach (var group in rowsWithHashes.GroupBy(row => row.PublicId))
                    {
                        members.Add(
                            group.Key,
                            group.Select(row => new ArchiveListReference(
                                    row.ContentHash,
                                    row.StockGameId,
                                    row.LapCount,
                                    row.DisableSpecialStageProperties
                                )
                            )
                                .ToArray()
                        );
                    }
                }

                var items = rows.Select(row => new AssetListSummary(
                        row.PublicId,
                        row.Name,
                        row.Description,
                        row.Kind?.ToString(),
                        row.Count,
                        row.UpdatedAt,
                        members.GetValueOrDefault(row.PublicId)?.Select(member => member.ContentHash).ToArray(),
                        members.GetValueOrDefault(row.PublicId)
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
                    .Where(entry => entry.ListId == list.Id)
                    .DescribePublicMembers()
                    .ToListAsync(ct);

                var summary = new AssetListSummary(
                    list.PublicId,
                    list.Name,
                    list.Description,
                    list.Kind?.ToString(),
                    entries.Count,
                    list.UpdatedAt,
                    entries.Select(entry => entry.ContentHash).ToArray(),
                    entries.Select(entry => new ArchiveListReference(
                            entry.ContentHash,
                            entry.StockGameId,
                            entry.LapCount,
                            entry.DisableSpecialStageProperties
                        )
                    ).ToArray()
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
                        && await AssetListRules.HasOtherKindAsync(db, list.Id, narrowed, ct))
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
                await UpdateMemberAsync(db, publicId, assetId, null, http, ct)
        );

        lists.MapPut(
            "/{publicId}/stock/{hash}",
            async (ArchiveDbContext db, string publicId, string hash, HttpContext http, CancellationToken ct) =>
                await UpdateMemberAsync(db, publicId, null, hash, http, ct)
        );

        lists.MapPut(
            "/{publicId}/assets/{assetId:int}/stage-settings",
            async (ArchiveDbContext db, string publicId, int assetId,
                AssetListStageUpdate request, HttpContext http, CancellationToken ct) =>
                await UpdateStageMemberAsync(db, publicId, assetId, null, request, http, ct)
        );

        lists.MapPut(
            "/{publicId}/stock/{hash}/stage-settings",
            async (ArchiveDbContext db, string publicId, string hash,
                AssetListStageUpdate request, HttpContext http, CancellationToken ct) =>
                await UpdateStageMemberAsync(db, publicId, null, hash, request, http, ct)
        );

        lists.MapDelete(
            "/{publicId}/assets/{assetId:int}",
            async (ArchiveDbContext db, string publicId, int assetId, HttpContext http, CancellationToken ct) =>
                await UpdateMemberAsync(db, publicId, assetId, null, http, ct, remove: true)
        );
        lists.MapDelete(
            "/{publicId}/stock/{hash}",
            async (ArchiveDbContext db, string publicId, string hash, HttpContext http, CancellationToken ct) =>
                await UpdateMemberAsync(db, publicId, null, hash, http, ct, remove: true)
        );
    }

    private static async Task<IResult> UpdateMemberAsync(
        ArchiveDbContext db,
        string publicId,
        int? assetId,
        string? stockHash,
        HttpContext http,
        CancellationToken ct,
        bool remove = false
    )
    {
        var (_, refusal) = await ResolveAdminAsync(db, http, ct);

        if (refusal is not null)
            return refusal;

        var list = await db.AssetLists.FirstOrDefaultAsync(candidate => candidate.PublicId == publicId, ct);

        if (list is null)
            return Results.NotFound();

        if (!remove)
        {
            var error = await AssetListRules.AddMemberAsync(db, list, assetId, stockHash, ct);

            return error is null ? Results.Ok(new { ok = true }) : Results.BadRequest(new { error });
        }

        var removed = await db.AssetListEntries
            .Where(entry => entry.ListId == list.Id && entry.AssetId == assetId && entry.StockHash == stockHash)
            .ExecuteDeleteAsync(ct);

        if (removed > 0)
        {
            list.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> UpdateStageMemberAsync(
        ArchiveDbContext db,
        string publicId,
        int? assetId,
        string? stockHash,
        AssetListStageUpdate request,
        HttpContext http,
        CancellationToken ct
    )
    {
        var (_, refusal) = await ResolveAdminAsync(db, http, ct);

        if (refusal is not null)
            return refusal;

        var entry = await db.AssetListEntries.Include(entry => entry.List)
            .Include(entry => entry.Asset).Include(entry => entry.StockAsset)
            .FirstOrDefaultAsync(
                entry => entry.List.PublicId == publicId
                         && entry.AssetId == assetId
                         && entry.StockHash == stockHash,
                ct
            );

        if (entry is null)
            return Results.NotFound();

        var error = await AssetListRules.UpdateStageSettingsAsync(
            db,
            entry,
            request.LapCount,
            request.DisableSpecialStageProperties,
            ct
        );

        return error is null ? Results.NoContent() : Results.BadRequest(new { error });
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
