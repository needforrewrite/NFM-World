using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>
/// Names achievements and moves the first five onto the full list. Seeding adds the rest; whoever already
/// has an item keeps it.
/// </summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261225120000_AchievementNames")]
public sealed class AchievementNames : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "AchievementName", table: "CosmeticItems", type: "TEXT", nullable: true);

        (string Key, string OldStat, long OldThreshold, string Stat, long Threshold, string Name)[] moved =
        [
            ("achievement:explosion", "wasting_wins", 10, "won_wasting", 100, "Casco Won't Cover This"),
            ("achievement:skid-red", "race_wins", 25, "won_racing", 100, "Checkered Past"),
            ("achievement:tinted-fire", "kills", 50, "kills", 50, "Scrapper"),
            ("achievement:toxic-fire", "kills", 250, "kills", 500, "Demolisher"),
            ("achievement:skid-black", "checkpoints", 500, "checkpoints", 500, "Regular Commute")
        ];

        // A rule an administrator has changed stays as it is.
        foreach (var item in moved)
            migrationBuilder.Sql(
                $"""
                 UPDATE "CosmeticItems"
                 SET "AchievementStat" = '{item.Stat}', "AchievementThreshold" = {item.Threshold},
                     "AchievementName" = '{item.Name.Replace("'", "''")}'
                 WHERE "SeedKey" = '{item.Key}' AND "AchievementStat" = '{item.OldStat}'
                   AND "AchievementThreshold" = {item.OldThreshold};
                 """
            );

        // Wins were only counted per kind of match before.
        foreach (var (stat, parts) in new[]
        {
            ("won_racing", "'race_wins', 'both_wins_racer'"), ("won_wasting", "'wasting_wins', 'both_wins_waster'")
        })
            migrationBuilder.Sql(
                $"""
                 INSERT INTO "UserStats" ("UserId", "Key", "Value")
                 SELECT "UserId", '{stat}', SUM("Value") FROM "UserStats" WHERE "Key" IN ({parts}) GROUP BY "UserId";
                 """
            );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""DELETE FROM "UserStats" WHERE "Key" IN ('won_racing', 'won_wasting');""");
        migrationBuilder.DropColumn(name: "AchievementName", table: "CosmeticItems");
    }
}
