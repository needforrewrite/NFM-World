using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NFMWorld.Archive.Validation;
using NFMWorldLibrary.Content;
using NFMWorldLibrary.Radpack;

namespace NFMWorld.Archive.Data;

public static class StockAssetIndex
{
    public const string Author = "NFM World (stock)";

    public static async Task RefreshAsync(
        ArchiveDbContext db,
        FileStorage storage,
        ValidatorRunner validator,
        ILogger logger,
        CancellationToken ct
    )
    {
        DirectoryInfo? export = null;

        try
        {
            export = Directory.CreateTempSubdirectory("nfmw-stock-");
            var result = await validator.RunAsync("stock-catalog", [export.FullName], ct);

            if (!result.Ok
                || result.Output is not { ValueKind: JsonValueKind.Object } output
                || !output.TryGetProperty("entries", out var manifest))
            {
                logger.LogWarning("Could not export stock assets: {Error}", result.Error ?? "Missing catalog manifest");

                return;
            }

            var entries = manifest.Deserialize<StockListing[]>() ?? [];
            var shippedStageIds = output.TryGetProperty("shippedStageIds", out var stages)
                ? stages.Deserialize<string[]>()?.ToHashSet(StringComparer.Ordinal) : null;
            var added = await ImportAsync(db, storage, export.FullName, entries, ct, shippedStageIds);
            logger.LogInformation("Indexed {Count} new stock assets", added);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                   or JsonException or DbUpdateException)
        {
            logger.LogWarning(ex, "Could not refresh the stock asset index");
        }
        finally
        {
            try
            {
                export?.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not remove the temporary stock export");
            }
        }
    }

    public static async Task<int> ImportAsync(
        ArchiveDbContext db,
        FileStorage storage,
        string export,
        IReadOnlyList<StockListing> entries,
        CancellationToken ct,
        IReadOnlySet<string>? shippedStageIds = null
    )
    {
        var hashes = entries.Select(entry => entry.Hash).Distinct().ToArray();
        var found = await db.StockAssets.Where(asset => hashes.Contains(asset.ContentHash))
            .ToDictionaryAsync(asset => asset.ContentHash, ct);
        var currentStageHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var added = 0;

        foreach (var entry in entries.DistinctBy(entry => entry.Hash))
        {
            if (entry.Kind is not (AssetKind.Car or AssetKind.Stage)
                || !ContentHashes.TryResolve(entry.Hash, out var hash)
                || entry.Hash != hash)
                continue;

            if (entry.Kind == AssetKind.Stage)
                currentStageHashes.TryAdd(entry.Id, hash);

            var existing = found.GetValueOrDefault(hash);

            if (existing is not null && storage.Exists(existing.StoragePath))
                continue;

            var bytes = await File.ReadAllBytesAsync(Path.Combine(export, hash), ct);

            if (StockCatalog.HashOf(bytes) != hash)
                throw new InvalidDataException($"Stock package '{entry.Id}' did not match its catalog hash.");

            var stored = await storage.PutAsync(bytes, ct);

            if (existing is not null)
            {
                existing.StoragePath = stored.RelativePath;
                existing.SizeBytes = stored.Size;

                continue;
            }

            db.StockAssets.Add(new StockAsset
            {
                GameId = entry.Id,
                Type = (AssetType)entry.Kind,
                Name = entry.Name,
                ContentHash = hash,
                StoragePath = stored.RelativePath,
                SizeBytes = stored.Size
            });
            added++;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        if (shippedStageIds is not null || currentStageHashes.Count > 0)
        {
            await db.StockAssets.Where(asset => asset.Type == AssetType.Stage).LoadAsync(ct);
            var stages = db.StockAssets.Local.Where(asset => asset.Type == AssetType.Stage).ToArray();
            var replacements = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var stage in stages)
            {
                if (shippedStageIds is not null)
                    stage.IsShipped = shippedStageIds.Contains(stage.GameId);

                if (!currentStageHashes.TryGetValue(stage.GameId, out var currentHash))
                    continue;

                stage.IsCurrentVersion = stage.ContentHash == currentHash;
                if (stage.IsShipped && !stage.IsCurrentVersion)
                    replacements.Add(stage.ContentHash, currentHash);
            }

            if (replacements.Count > 0)
                await UpdateStageListMembersAsync(db, replacements, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return added;
    }

    private static async Task UpdateStageListMembersAsync(
        ArchiveDbContext db,
        Dictionary<string, string> replacements,
        CancellationToken ct
    )
    {
        var hashes = replacements.Keys.Concat(replacements.Values).Distinct().ToArray();
        var entries = await db.AssetListEntries.Include(entry => entry.List)
            .Where(entry => entry.StockHash != null && hashes.Contains(entry.StockHash))
            .OrderBy(entry => entry.Position).ThenBy(entry => entry.Id)
            .ToListAsync(ct);
        var groups = entries.GroupBy(entry => (entry.ListId,
            Hash: replacements.GetValueOrDefault(entry.StockHash!, entry.StockHash!))).ToArray();

        // Drop duplicate memberships before changing the surviving entry's unique list/hash pair.
        db.AssetListEntries.RemoveRange(groups.SelectMany(group => group.Skip(1)));
        await db.SaveChangesAsync(ct);

        foreach (var group in groups)
        {
            var entry = group.First();
            if (entry.StockHash != group.Key.Hash || group.Count() > 1)
                entry.List.UpdatedAt = DateTimeOffset.UtcNow;
            entry.StockHash = group.Key.Hash;
        }
    }
}
