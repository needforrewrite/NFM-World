using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NFMWorld.Archive.Migrations;

/// <inheritdoc />
public partial class _20261204194126_SocialFeatures : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Bio",
            table: "Users",
            type: "TEXT",
            maxLength: 2000,
            nullable: true
        );

        migrationBuilder.AddColumn<string>(
            name: "AvatarHash",
            table: "Users",
            type: "TEXT",
            maxLength: 64,
            nullable: true
        );

        migrationBuilder.AddColumn<string>(
            name: "AvatarStoragePath",
            table: "Users",
            type: "TEXT",
            maxLength: 256,
            nullable: true
        );

        migrationBuilder.AddColumn<string>(
            name: "AvatarContentType",
            table: "Users",
            type: "TEXT",
            maxLength: 64,
            nullable: true
        );

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AvatarUpdatedAt",
            table: "Users",
            type: "TEXT",
            nullable: true
        );

        migrationBuilder.AddColumn<long>(
            name: "CreatedAtUnixMs",
            table: "Assets",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L
        );

        migrationBuilder.AddColumn<long>(
            name: "UpdatedAtUnixMs",
            table: "Assets",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L
        );

        migrationBuilder.AddColumn<bool>(
            name: "CommentsEnabled",
            table: "Assets",
            type: "INTEGER",
            nullable: false,
            defaultValue: true
        );

        migrationBuilder.AddColumn<int>(
            name: "UpvoteCount",
            table: "Assets",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0
        );

        migrationBuilder.AddColumn<int>(
            name: "DownvoteCount",
            table: "Assets",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0
        );

        migrationBuilder.CreateTable(
            name: "AssetVotes",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                Value = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AssetVotes", x => x.Id);
                table.ForeignKey(
                    name: "FK_AssetVotes_Assets_AssetId",
                    column: x => x.AssetId,
                    principalTable: "Assets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
                table.ForeignKey(
                    name: "FK_AssetVotes_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "AssetComments",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                AssetId = table.Column<int>(type: "INTEGER", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                Body = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                CreatedAtUnixMs = table.Column<long>(type: "INTEGER", nullable: false),
                IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                DeletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                DeletedByUserId = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AssetComments", x => x.Id);
                table.ForeignKey(
                    name: "FK_AssetComments_Assets_AssetId",
                    column: x => x.AssetId,
                    principalTable: "Assets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
                table.ForeignKey(
                    name: "FK_AssetComments_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        migrationBuilder.CreateTable(
            name: "Reports",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ReporterUserId = table.Column<int>(type: "INTEGER", nullable: true),
                TargetKind = table.Column<byte>(type: "INTEGER", nullable: false),
                TargetId = table.Column<int>(type: "INTEGER", nullable: false),
                TargetUserId = table.Column<int>(type: "INTEGER", nullable: true),
                Reason = table.Column<byte>(type: "INTEGER", nullable: false),
                Details = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                Status = table.Column<byte>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                ResolvedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                ResolvedByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                ResolutionNote = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reports", x => x.Id);
                table.ForeignKey(
                    name: "FK_Reports_Users_ReporterUserId",
                    column: x => x.ReporterUserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull
                );
            }
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetVotes_AssetId_UserId",
            table: "AssetVotes",
            columns: new[] { "AssetId", "UserId" },
            unique: true
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetVotes_UserId",
            table: "AssetVotes",
            column: "UserId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetComments_AssetId_Id",
            table: "AssetComments",
            columns: new[] { "AssetId", "Id" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_AssetComments_UserId",
            table: "AssetComments",
            column: "UserId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_Reports_ReporterUserId",
            table: "Reports",
            column: "ReporterUserId"
        );

        migrationBuilder.CreateIndex(
            name: "IX_Reports_Status_Id",
            table: "Reports",
            columns: new[] { "Status", "Id" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_Reports_TargetKind_TargetId",
            table: "Reports",
            columns: new[] { "TargetKind", "TargetId" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_Assets_CreatedAtUnixMs_Id",
            table: "Assets",
            columns: new[] { "CreatedAtUnixMs", "Id" }
        );

        migrationBuilder.CreateIndex(
            name: "IX_Assets_UpdatedAtUnixMs_Id",
            table: "Assets",
            columns: new[] { "UpdatedAtUnixMs", "Id" }
        );

        // Existing rows predate the millisecond sort keys; strftime handles the DateTimeOffset
        // text SQLite stores. A parse failure falls back to the id order.
        migrationBuilder.Sql(
            """
            UPDATE "Assets"
            SET "CreatedAtUnixMs" = COALESCE(CAST(strftime('%s', "CreatedAt") AS INTEGER) * 1000, 0),
                "UpdatedAtUnixMs" = COALESCE(
                    CAST(strftime('%s', COALESCE("UpdatedAt", "CreatedAt")) AS INTEGER) * 1000,
                    0
                );
            """
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_Assets_CreatedAtUnixMs_Id", table: "Assets");
        migrationBuilder.DropIndex(name: "IX_Assets_UpdatedAtUnixMs_Id", table: "Assets");

        migrationBuilder.DropTable(name: "Reports");
        migrationBuilder.DropTable(name: "AssetComments");
        migrationBuilder.DropTable(name: "AssetVotes");

        migrationBuilder.DropColumn(name: "DownvoteCount", table: "Assets");
        migrationBuilder.DropColumn(name: "UpvoteCount", table: "Assets");
        migrationBuilder.DropColumn(name: "CommentsEnabled", table: "Assets");
        migrationBuilder.DropColumn(name: "UpdatedAtUnixMs", table: "Assets");
        migrationBuilder.DropColumn(name: "CreatedAtUnixMs", table: "Assets");

        migrationBuilder.DropColumn(name: "AvatarUpdatedAt", table: "Users");
        migrationBuilder.DropColumn(name: "AvatarContentType", table: "Users");
        migrationBuilder.DropColumn(name: "AvatarStoragePath", table: "Users");
        migrationBuilder.DropColumn(name: "AvatarHash", table: "Users");
        migrationBuilder.DropColumn(name: "Bio", table: "Users");
    }
}
