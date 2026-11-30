using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261130130000_SeparateStockAssets")]
public sealed class SeparateStockAssets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        """
        CREATE TABLE StockAssets (
            ContentHash TEXT NOT NULL PRIMARY KEY,
            GameId TEXT NOT NULL,
            Name TEXT NOT NULL,
            Type INTEGER NOT NULL,
            StoragePath TEXT NOT NULL,
            SizeBytes INTEGER NOT NULL,
            IsListed INTEGER NOT NULL
        );
        INSERT OR IGNORE INTO StockAssets (ContentHash, GameId, Name, Type, StoragePath, SizeBytes, IsListed)
        SELECT ContentHash, StockId, Name, Type, StoragePath, SizeBytes,
               IsPublic AND NOT IsTakedown AND ReviewStatus IN (0, 2)
        FROM Assets WHERE StockId IS NOT NULL ORDER BY Id;

        CREATE TABLE NewAssetListEntries (
            Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            ListId INTEGER NOT NULL REFERENCES AssetLists (Id) ON DELETE CASCADE,
            AssetId INTEGER REFERENCES Assets (Id) ON DELETE CASCADE,
            StockHash TEXT REFERENCES StockAssets (ContentHash) ON DELETE CASCADE,
            Position INTEGER NOT NULL,
            CONSTRAINT CK_AssetListEntries_AssetSource CHECK ((AssetId IS NULL) <> (StockHash IS NULL))
        );
        CREATE UNIQUE INDEX IX_AssetListEntries_ListId_StockHash ON NewAssetListEntries (ListId, StockHash);
        INSERT OR IGNORE INTO NewAssetListEntries (Id, ListId, AssetId, StockHash, Position)
        SELECT entry.Id, entry.ListId, CASE WHEN asset.StockId IS NULL THEN entry.AssetId END,
               CASE WHEN asset.StockId IS NOT NULL THEN asset.ContentHash END, entry.Position
        FROM AssetListEntries entry JOIN Assets asset ON asset.Id = entry.AssetId
        ORDER BY entry.Position, entry.Id;
        DROP TABLE AssetListEntries;
        ALTER TABLE NewAssetListEntries RENAME TO AssetListEntries;
        CREATE INDEX IX_AssetListEntries_AssetId ON AssetListEntries (AssetId);
        CREATE INDEX IX_AssetListEntries_StockHash ON AssetListEntries (StockHash);
        CREATE UNIQUE INDEX IX_AssetListEntries_ListId_AssetId ON AssetListEntries (ListId, AssetId);

        DELETE FROM Assets WHERE StockId IS NOT NULL;
        ALTER TABLE Assets DROP COLUMN StockId;
        """
    );

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        """
        ALTER TABLE Assets ADD COLUMN StockId TEXT;
        INSERT INTO Assets (StockId, Name, Type, ContentHash, StoragePath, SizeBytes,
                            IsPublic, IsValidated, IsTakedown, ReviewStatus, CreatedAt, DownloadCount)
        SELECT GameId, Name, Type, ContentHash, StoragePath, SizeBytes,
               IsListed, 1, 0, 2, '1970-01-01T00:00:00+00:00', 0
        FROM StockAssets;

        CREATE TABLE NewAssetListEntries (
            Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            ListId INTEGER NOT NULL REFERENCES AssetLists (Id) ON DELETE CASCADE,
            AssetId INTEGER NOT NULL REFERENCES Assets (Id) ON DELETE CASCADE,
            Position INTEGER NOT NULL
        );
        INSERT INTO NewAssetListEntries (Id, ListId, AssetId, Position)
        SELECT entry.Id, entry.ListId, COALESCE(entry.AssetId, asset.Id), entry.Position
        FROM AssetListEntries entry
        LEFT JOIN Assets asset ON asset.ContentHash = entry.StockHash AND asset.StockId IS NOT NULL;
        DROP TABLE AssetListEntries;
        ALTER TABLE NewAssetListEntries RENAME TO AssetListEntries;
        CREATE INDEX IX_AssetListEntries_AssetId ON AssetListEntries (AssetId);
        CREATE UNIQUE INDEX IX_AssetListEntries_ListId_AssetId ON AssetListEntries (ListId, AssetId);
        DROP TABLE StockAssets;
        """
    );
}
