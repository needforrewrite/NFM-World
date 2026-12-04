using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

[DbContext(typeof(ArchiveDbContext))]
[Migration("20261204220000_ArchiveCommentsSetting")]
public sealed class ArchiveCommentsSetting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<bool>("CommentsEnabled", "Settings", type: "INTEGER", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn("CommentsEnabled", "Settings");
}
