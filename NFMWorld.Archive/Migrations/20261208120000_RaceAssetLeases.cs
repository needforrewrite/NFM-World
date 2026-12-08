using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261208120000_RaceAssetLeases")]
public sealed class RaceAssetLeases : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RaceAssetLeases",
            columns: table => new
            {
                MatchKey = table.Column<Guid>(type: "TEXT", nullable: false),
                ContentHash = table.Column<string>(type: "TEXT", nullable: false),
                StoragePath = table.Column<string>(type: "TEXT", nullable: false),
                AssetId = table.Column<int>(type: "INTEGER", nullable: true),
                StockGameId = table.Column<string>(type: "TEXT", nullable: true),
                ExpiresAtUnixMs = table.Column<long>(type: "INTEGER", nullable: false),
                Released = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_RaceAssetLeases", lease => new { lease.MatchKey, lease.ContentHash })
        );
        migrationBuilder.CreateIndex(
            "IX_RaceAssetLeases_ContentHash_ExpiresAtUnixMs",
            "RaceAssetLeases",
            ["ContentHash", "ExpiresAtUnixMs"]
        );
        migrationBuilder.CreateIndex("IX_RaceAssetLeases_StoragePath", "RaceAssetLeases", "StoragePath");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("RaceAssetLeases");
}
