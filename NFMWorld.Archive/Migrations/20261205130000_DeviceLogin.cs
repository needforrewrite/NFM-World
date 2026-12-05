using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Lets the game client complete a Discord sign-in that happens in the browser.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261205130000_DeviceLogin")]
public sealed class DeviceLoginGrants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "DeviceHash", table: "OauthPending", type: "TEXT", nullable: true);

        migrationBuilder.CreateTable(
            name: "DeviceLoginGrants",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                DeviceHash = table.Column<string>(type: "TEXT", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table => { table.PrimaryKey("PK_DeviceLoginGrants", x => x.Id); }
        );
        migrationBuilder.CreateIndex(
            name: "IX_DeviceLoginGrants_DeviceHash",
            table: "DeviceLoginGrants",
            column: "DeviceHash",
            unique: true
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("DeviceLoginGrants");
        migrationBuilder.DropColumn("DeviceHash", "OauthPending");
    }
}
