using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20270102120000_CosmeticRarities")]
public sealed class CosmeticRarities : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        """
        CREATE TABLE "CosmeticRarities" (
            "Id" TEXT PRIMARY KEY NOT NULL, "Name" TEXT NOT NULL, "Color" INTEGER NOT NULL,
            "SortOrder" INTEGER NOT NULL, "Weight" INTEGER NOT NULL,
            "Price" INTEGER NOT NULL, "DuplicatePoints" INTEGER NOT NULL
        );
        CREATE UNIQUE INDEX "IX_CosmeticRarities_Name" ON "CosmeticRarities" ("Name");
        INSERT INTO "CosmeticRarities" VALUES
            ('Common', 'Common', 0x9EAABE, 0, 100, 100, 10),
            ('Uncommon', 'Uncommon', 0x56CC70, 1, 40, 250, 25),
            ('Rare', 'Rare', 0xB868FF, 2, 15, 600, 60),
            ('UltraRare', 'Ultra rare', 0xFFB22E, 3, 3, 1500, 150);
        """
    );

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder
            .Sql("UPDATE CosmeticItems SET Rarity = 'Common' WHERE Rarity NOT IN ('Common','Uncommon','Rare','UltraRare')");
        migrationBuilder.DropTable("CosmeticRarities");
    }
}
