using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Adds reported hardware fingerprints and hardware bans.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20270101120000_HwidBans")]
public sealed class HwidBans : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Hwid",
            table: "Users",
            type: "TEXT",
            maxLength: 128,
            nullable: true
        );

        migrationBuilder.AddColumn<string>(
            name: "HwidCpu",
            table: "Users",
            type: "TEXT",
            maxLength: 8,
            nullable: true
        );

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "HwidUpdatedAt",
            table: "Users",
            type: "TEXT",
            nullable: true
        );

        migrationBuilder.CreateTable(
            name: "HwidBans",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Hwid = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                HwidCpu = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                Reason = table.Column<string>(type: "TEXT", nullable: true),
                ActorUserId = table.Column<int>(type: "INTEGER", nullable: true),
                ActorName = table.Column<string>(type: "TEXT", nullable: true),
                TargetUserId = table.Column<int>(type: "INTEGER", nullable: true),
                TargetName = table.Column<string>(type: "TEXT", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_HwidBans", x => x.Id)
        );

        migrationBuilder.CreateIndex(name: "IX_Users_HwidCpu", table: "Users", column: "HwidCpu");
        migrationBuilder.CreateIndex(name: "IX_HwidBans_HwidCpu", table: "HwidBans", column: "HwidCpu");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "HwidBans");
        migrationBuilder.DropIndex(name: "IX_Users_HwidCpu", table: "Users");
        migrationBuilder.DropColumn(name: "Hwid", table: "Users");
        migrationBuilder.DropColumn(name: "HwidCpu", table: "Users");
        migrationBuilder.DropColumn(name: "HwidUpdatedAt", table: "Users");
    }
}
