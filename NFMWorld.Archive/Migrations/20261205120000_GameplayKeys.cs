using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>
/// Time-trial boards move from content hashes to gameplay keys. Existing rows keep their content
/// hashes and get null keys; the startup backfill derives the keys from each stored replay.
/// </summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261205120000_GameplayKeys")]
public sealed class GameplayKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_TimeTrials_UserId_StageHash_CarHash", "TimeTrials");
        migrationBuilder.DropIndex("IX_TimeTrials_StageHash_CarHash_TotalTicks", "TimeTrials");

        migrationBuilder.AddColumn<string>(name: "StageKey", table: "TimeTrials", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "CarKey", table: "TimeTrials", type: "TEXT", nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_TimeTrials_UserId_StageKey_CarKey",
            table: "TimeTrials",
            columns: ["UserId", "StageKey", "CarKey"],
            unique: true
        );
        migrationBuilder.CreateIndex(
            name: "IX_TimeTrials_StageKey_CarKey_TotalTicks",
            table: "TimeTrials",
            columns: ["StageKey", "CarKey", "TotalTicks"]
        );

        migrationBuilder.CreateTable(
            name: "GameplayKeys",
            columns: table => new
            {
                ContentHash = table.Column<string>(type: "TEXT", nullable: false),
                Kind = table.Column<byte>(type: "INTEGER", nullable: false),
                IdentityVersion = table.Column<int>(type: "INTEGER", nullable: false),
                Key = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GameplayKeys", x => new { x.ContentHash, x.Kind, x.IdentityVersion });
            }
        );
        migrationBuilder.CreateIndex(
            name: "IX_GameplayKeys_Kind_IdentityVersion_Key",
            table: "GameplayKeys",
            columns: ["Kind", "IdentityVersion", "Key"]
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("GameplayKeys");
        migrationBuilder.DropIndex("IX_TimeTrials_StageKey_CarKey_TotalTicks", "TimeTrials");
        migrationBuilder.DropIndex("IX_TimeTrials_UserId_StageKey_CarKey", "TimeTrials");
        migrationBuilder.DropColumn("StageKey", "TimeTrials");
        migrationBuilder.DropColumn("CarKey", "TimeTrials");

        migrationBuilder.CreateIndex(
            name: "IX_TimeTrials_StageHash_CarHash_TotalTicks",
            table: "TimeTrials",
            columns: ["StageHash", "CarHash", "TotalTicks"]
        );
        migrationBuilder.CreateIndex(
            name: "IX_TimeTrials_UserId_StageHash_CarHash",
            table: "TimeTrials",
            columns: ["UserId", "StageHash", "CarHash"],
            unique: true
        );
    }
}
