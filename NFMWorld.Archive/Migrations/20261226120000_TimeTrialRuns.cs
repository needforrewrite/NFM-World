using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Adds ranked time-trial runs. Times already on the boards stay there, unverified.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261226120000_TimeTrialRuns")]
public sealed class TimeTrialRuns : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsVerified",
            table: "TimeTrials",
            type: "INTEGER",
            nullable: false,
            defaultValue: false
        );

        migrationBuilder.CreateTable(
            name: "TimeTrialRuns",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                RunId = table.Column<string>(type: "TEXT", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                StageKey = table.Column<string>(type: "TEXT", nullable: false),
                CarKey = table.Column<string>(type: "TEXT", nullable: false),
                Seed = table.Column<int>(type: "INTEGER", nullable: false),
                IssuedAtUnixMs = table.Column<long>(type: "INTEGER", nullable: false),
                FinishedAtUnixMs = table.Column<long>(type: "INTEGER", nullable: true),
                Ticks = table.Column<int>(type: "INTEGER", nullable: true),
                Digest = table.Column<string>(type: "TEXT", nullable: true),
                UsedAtUnixMs = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TimeTrialRuns", x => x.Id);
                table.ForeignKey(
                    name: "FK_TimeTrialRuns_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        migrationBuilder.CreateIndex(name: "IX_TimeTrialRuns_RunId", table: "TimeTrialRuns", column: "RunId", unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_TimeTrialRuns_UserId_IssuedAtUnixMs",
            table: "TimeTrialRuns",
            columns: ["UserId", "IssuedAtUnixMs"]
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "TimeTrialRuns");
        migrationBuilder.DropColumn(name: "IsVerified", table: "TimeTrials");
    }
}
