using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261223120000_CosmeticInventory")]
public sealed class CosmeticInventory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CosmeticItems",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                SeedKey = table.Column<string>(type: "TEXT", nullable: true),
                Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Value = table.Column<string>(type: "TEXT", nullable: false),
                Colors = table.Column<string>(type: "TEXT", nullable: false),
                Dyeable = table.Column<bool>(type: "INTEGER", nullable: false),
                Rarity = table.Column<string>(type: "TEXT", nullable: false),
                Source = table.Column<string>(type: "TEXT", nullable: false),
                AchievementStat = table.Column<string>(type: "TEXT", nullable: true),
                AchievementThreshold = table.Column<long>(type: "INTEGER", nullable: false),
                CampaignKey = table.Column<string>(type: "TEXT", nullable: true),
                EventStartsAtUnixMs = table.Column<long>(type: "INTEGER", nullable: true),
                EventEndsAtUnixMs = table.Column<long>(type: "INTEGER", nullable: true),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_CosmeticItems", row => row.Id)
        );
        migrationBuilder.CreateIndex("IX_CosmeticItems_SeedKey", "CosmeticItems", "SeedKey", unique: true);

        migrationBuilder.CreateTable(
            name: "InventoryItems",
            columns: table => new
            {
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                ItemId = table.Column<int>(type: "INTEGER", nullable: false),
                Source = table.Column<string>(type: "TEXT", nullable: false),
                GrantedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InventoryItems", row => new { row.UserId, row.ItemId });
                table.ForeignKey(
                    "FK_InventoryItems_Users_UserId",
                    row => row.UserId,
                    "Users",
                    "Id",
                    onDelete: ReferentialAction.Cascade
                );
                table.ForeignKey(
                    "FK_InventoryItems_CosmeticItems_ItemId",
                    row => row.ItemId,
                    "CosmeticItems",
                    "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );
        migrationBuilder.CreateIndex("IX_InventoryItems_ItemId", "InventoryItems", "ItemId");

        migrationBuilder.CreateTable(
            name: "CosmeticAccounts",
            columns: table => new
            {
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                MadnessPoints = table.Column<int>(type: "INTEGER", nullable: false),
                Supporter = table.Column<bool>(type: "INTEGER", nullable: false),
                SupporterCode = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_CosmeticAccounts", row => row.UserId)
        );
        migrationBuilder.CreateIndex(
            "IX_CosmeticAccounts_SupporterCode",
            "CosmeticAccounts",
            "SupporterCode",
            unique: true
        );

        migrationBuilder.CreateTable(
            name: "UserStats",
            columns: table => new
            {
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                Key = table.Column<string>(type: "TEXT", nullable: false),
                Value = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_UserStats", row => new { row.UserId, row.Key })
        );

        migrationBuilder.CreateTable(
            name: "Donations",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                TransactionId = table.Column<string>(type: "TEXT", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: true),
                FromName = table.Column<string>(type: "TEXT", nullable: false),
                Message = table.Column<string>(type: "TEXT", nullable: true),
                Amount = table.Column<string>(type: "TEXT", nullable: true),
                Currency = table.Column<string>(type: "TEXT", nullable: true),
                Type = table.Column<string>(type: "TEXT", nullable: true),
                DiscordUserId = table.Column<string>(type: "TEXT", nullable: true),
                ReceivedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_Donations", row => row.Id)
        );
        migrationBuilder.CreateIndex("IX_Donations_TransactionId", "Donations", "TransactionId", unique: true);

        migrationBuilder.CreateTable(
            name: "DropLog",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                MatchKey = table.Column<string>(type: "TEXT", nullable: false),
                ItemId = table.Column<int>(type: "INTEGER", nullable: false),
                Duplicate = table.Column<bool>(type: "INTEGER", nullable: false),
                Points = table.Column<int>(type: "INTEGER", nullable: false),
                GrantedAtUnixMs = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_DropLog", row => row.Id)
        );
        migrationBuilder.CreateIndex("IX_DropLog_UserId_GrantedAtUnixMs", "DropLog", ["UserId", "GrantedAtUnixMs"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("InventoryItems");
        migrationBuilder.DropTable("CosmeticItems");
        migrationBuilder.DropTable("CosmeticAccounts");
        migrationBuilder.DropTable("UserStats");
        migrationBuilder.DropTable("Donations");
        migrationBuilder.DropTable("DropLog");
    }
}
