using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Repairs update sort keys left behind by staff stat and stage-code edits.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261229120000_AssetUpdatedSortKeys")]
public sealed class AssetUpdatedSortKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // strftime gives whole seconds, so only keys that are behind are touched; correct ones keep their milliseconds.
        migrationBuilder.Sql(
            """
            UPDATE "Assets"
            SET "UpdatedAtUnixMs" = CAST(strftime('%s', "UpdatedAt") AS INTEGER) * 1000
            WHERE CAST(strftime('%s', "UpdatedAt") AS INTEGER) * 1000 > "UpdatedAtUnixMs";
            """
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
