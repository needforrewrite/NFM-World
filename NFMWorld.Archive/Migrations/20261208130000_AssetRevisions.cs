using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261208130000_AssetRevisions")]
public sealed class AssetRevisions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AssetRevisions",
            columns: table => new
            {
                ContentHash = table.Column<string>(type: "TEXT", nullable: false),
                AssetId = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AssetRevisions", row => row.ContentHash);
                table.ForeignKey(
                    "FK_AssetRevisions_Assets_AssetId",
                    row => row.AssetId,
                    "Assets",
                    "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );
        migrationBuilder.CreateIndex("IX_AssetRevisions_AssetId", "AssetRevisions", "AssetId");
        migrationBuilder.Sql(
            """
            CREATE TRIGGER TrackPublishedAssetRevision AFTER UPDATE OF ContentHash ON Assets
            WHEN OLD.ContentHash <> NEW.ContentHash AND OLD.IsPublic = 1 AND OLD.IsTakedown = 0
                 AND OLD.ReviewStatus IN (0, 2)
            BEGIN
                INSERT INTO AssetRevisions (ContentHash, AssetId) VALUES (OLD.ContentHash, OLD.Id)
                ON CONFLICT(ContentHash) DO UPDATE SET AssetId = excluded.AssetId;
            END;
            """
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER TrackPublishedAssetRevision;");
        migrationBuilder.DropTable("AssetRevisions");
    }
}
