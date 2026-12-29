using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Test;

[TestClass]
public class AssetUpdatedSortKeysMigrationTests
{
    [TestMethod]
    public async Task Upgrade_RepairsOnlyStaleKeys()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ArchiveDbContext>().UseSqlite(connection).Options;
        await using var db = new ArchiveDbContext(options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261226120000_TimeTrialRuns");

        var created = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var updated = new DateTimeOffset(2026, 12, 10, 21, 0, 6, 789, TimeSpan.Zero);
        db.Assets.AddRange(Row("stale", updated), Row("correct", updated), Row("never", null));
        await db.SaveChangesAsync();
        await db.Assets.Where(asset => asset.Name == "stale")
            .ExecuteUpdateAsync(set => set.SetProperty(asset => asset.UpdatedAtUnixMs, created.ToUnixTimeMilliseconds()));

        await migrator.MigrateAsync();

        var keys = await db.Assets.AsNoTracking().ToDictionaryAsync(asset => asset.Name, asset => asset.UpdatedAtUnixMs);
        Assert.AreEqual(updated.ToUnixTimeSeconds() * 1000, keys["stale"]);
        Assert.AreEqual(updated.ToUnixTimeMilliseconds(), keys["correct"]);
        Assert.AreEqual(created.ToUnixTimeMilliseconds(), keys["never"]);

        Asset Row(string name, DateTimeOffset? updatedAt) => new()
        {
            Type = AssetType.Car,
            Name = name,
            ContentHash = name,
            StoragePath = name,
            CreatedAt = created,
            UpdatedAt = updatedAt
        };
    }
}
