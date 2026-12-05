using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Records when an account last renamed itself, for the rename cooldown.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261205140000_UsernameChange")]
public sealed class AddUsernameChangedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "UsernameChangedAt",
            table: "Users",
            type: "TEXT",
            nullable: true
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("UsernameChangedAt", "Users");
    }
}
