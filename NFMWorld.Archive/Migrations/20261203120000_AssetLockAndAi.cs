using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261203120000_AssetLockAndAi")]
public sealed class AssetLockAndAi : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            "IsContentLocked",
            "Assets",
            type: "INTEGER",
            nullable: false,
            defaultValue: false
        );
        migrationBuilder.AddColumn<bool>("IsAiGenerated", "Assets", type: "INTEGER", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("IsAiGenerated", "Assets");
        migrationBuilder.DropColumn("IsContentLocked", "Assets");
    }
}
