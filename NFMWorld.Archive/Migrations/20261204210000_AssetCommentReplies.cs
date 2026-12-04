using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261204210000_AssetCommentReplies")]
public sealed class AssetCommentReplies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE "AssetComments" ADD COLUMN "ParentCommentId" INTEGER
                REFERENCES "AssetComments" ("Id") ON DELETE SET NULL;
            """
        );
        migrationBuilder.CreateIndex(
            name: "IX_AssetComments_ParentCommentId_AssetId_Id",
            table: "AssetComments",
            columns: ["ParentCommentId", "AssetId", "Id"]
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_AssetComments_ParentCommentId_AssetId_Id", "AssetComments");
        migrationBuilder.Sql("""ALTER TABLE "AssetComments" DROP COLUMN "ParentCommentId";""");
    }
}
