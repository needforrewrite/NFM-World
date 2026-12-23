using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Marks items their owner has not looked at yet. Everything already owned counts as seen.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261224120000_InventorySeen")]
public sealed class InventorySeen : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "Seen",
            table: "InventoryItems",
            type: "INTEGER",
            nullable: false,
            defaultValue: false
        );
        migrationBuilder.Sql("UPDATE \"InventoryItems\" SET \"Seen\" = 1;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name: "Seen", table: "InventoryItems");
}
