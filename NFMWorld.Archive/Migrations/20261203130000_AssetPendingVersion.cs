using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261203130000_AssetPendingVersion")]
public sealed class AssetPendingVersion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AssetPendingVersions",
            columns: table => new
            {
                AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", nullable: false),
                StoragePath = table.Column<string>(type: "TEXT", nullable: false),
                SizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AssetPendingVersions", x => x.AssetId);

                table.ForeignKey(
                    name: "FK_AssetPendingVersions_Assets_AssetId",
                    column: x => x.AssetId,
                    principalTable: "Assets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetPendingVersions_ContentHash",
            table: "AssetPendingVersions",
            column: "ContentHash"
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable("AssetPendingVersions");
}
