using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261205150000_StageListSettings")]
public sealed class StageListSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("LapCount", "AssetListEntries", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<bool>(
            "DisableSpecialStageProperties",
            "AssetListEntries",
            type: "INTEGER",
            nullable: false,
            defaultValue: false
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("LapCount", "AssetListEntries");
        migrationBuilder.DropColumn("DisableSpecialStageProperties", "AssetListEntries");
    }
}
