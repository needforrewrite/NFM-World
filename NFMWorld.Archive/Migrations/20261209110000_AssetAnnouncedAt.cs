using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NFMWorld.Archive.Data;

namespace NFMWorld.Archive.Migrations;

/// <summary>Tracks which uploads have already been announced on Discord.</summary>
[DbContext(typeof(ArchiveDbContext))]
[Migration("20261209110000_AssetAnnouncedAt")]
public sealed class AssetAnnouncedAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AnnouncedAt",
            table: "Assets",
            type: "TEXT",
            nullable: true
        );

        // Uploads that are already public predate announcements. Marking them keeps the first
        // deployment from replaying the whole archive into the channel. Pending or hidden rows
        // stay unmarked so their first real listing still announces.
        migrationBuilder.Sql(
            "UPDATE \"Assets\" SET \"AnnouncedAt\" = '2026-12-09 11:00:00.0000000+00:00' "
            + "WHERE \"AnnouncedAt\" IS NULL AND \"IsPublic\" = 1 AND \"IsTakedown\" = 0 "
            + "AND \"ReviewStatus\" IN (0, 2);"
        );
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name: "AnnouncedAt", table: "Assets");
}
