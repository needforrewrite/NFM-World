using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261129120000_AssetLists")]
public sealed class AssetLists : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AssetLists",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                PublicId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                Description = table.Column<string>(
                    type: "TEXT",
                    maxLength: 4000,
                    nullable: true
                ),
                Kind = table.Column<byte>(type: "INTEGER", nullable: true),
                IsPublic = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table => { table.PrimaryKey("PK_AssetLists", x => x.Id); }
        );

        migrationBuilder.CreateTable(
            name: "AssetListEntries",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ListId = table.Column<int>(type: "INTEGER", nullable: false),
                AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AssetListEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_AssetListEntries_AssetLists_ListId",
                    column: x => x.ListId,
                    principalTable: "AssetLists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
                table.ForeignKey(
                    name: "FK_AssetListEntries_Assets_AssetId",
                    column: x => x.AssetId,
                    principalTable: "Assets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetLists_IsPublic",
            table: "AssetLists",
            column: "IsPublic"
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetLists_PublicId",
            table: "AssetLists",
            column: "PublicId",
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetListEntries_AssetId",
            table: "AssetListEntries",
            column: "AssetId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetListEntries_ListId_AssetId",
            table: "AssetListEntries",
            columns: new[] { "ListId", "AssetId" },
            unique: true
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AssetListEntries");
        migrationBuilder.DropTable(name: "AssetLists");
    }
}
