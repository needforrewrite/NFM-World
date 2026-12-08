using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261209100000_CurrentStockStageVersions")]
public sealed class CurrentStockStageVersions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            "IsCurrentVersion",
            "StockAssets",
            type: "INTEGER",
            nullable: false,
            defaultValue: true
        );
        migrationBuilder.CreateIndex(
            "IX_StockAssets_Type_GameId_IsCurrentVersion",
            "StockAssets",
            ["Type", "GameId", "IsCurrentVersion"]
        );

        // Historical rows have no import timestamp. The last inserted version is used until the next catalog refresh.
        migrationBuilder.Sql(
            """
            UPDATE StockAssets AS stage
            SET IsCurrentVersion = 0
            WHERE stage.Type = 1 AND EXISTS (
                SELECT 1 FROM StockAssets AS newer
                WHERE newer.Type = 1 AND newer.GameId = stage.GameId AND newer.rowid > stage.rowid
            );

            WITH ranked AS (
                SELECT entry.Id,
                    ROW_NUMBER() OVER (PARTITION BY entry.ListId, stage.GameId ORDER BY entry.Position, entry.Id) AS rank
                FROM AssetListEntries AS entry
                JOIN StockAssets AS stage ON stage.ContentHash = entry.StockHash AND stage.Type = 1
                WHERE EXISTS (SELECT 1 FROM StockAssets AS current
                    WHERE current.Type = 1 AND current.GameId = stage.GameId
                        AND current.IsCurrentVersion = 1 AND current.IsShipped = 1)
            )
            DELETE FROM AssetListEntries WHERE Id IN (SELECT Id FROM ranked WHERE rank > 1);

            UPDATE AssetListEntries AS entry
            SET StockHash = current.ContentHash
            FROM StockAssets AS stage JOIN StockAssets AS current ON current.Type = 1
                AND current.GameId = stage.GameId AND current.IsCurrentVersion = 1 AND current.IsShipped = 1
            WHERE entry.StockHash = stage.ContentHash AND stage.Type = 1 AND stage.ContentHash <> current.ContentHash;
            """
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_StockAssets_Type_GameId_IsCurrentVersion", "StockAssets");
        migrationBuilder.DropColumn("IsCurrentVersion", "StockAssets");
    }
}
