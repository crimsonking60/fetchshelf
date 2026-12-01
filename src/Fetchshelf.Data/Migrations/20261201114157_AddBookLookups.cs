using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddBookLookups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BookLookups",
            columns: table => new
            {
                TorrentId = table.Column<string>(type: "TEXT", nullable: false),
                Source = table.Column<string>(type: "TEXT", nullable: true),
                MatchedBy = table.Column<string>(type: "TEXT", nullable: true),
                ExternalId = table.Column<string>(type: "TEXT", nullable: true),
                Url = table.Column<string>(type: "TEXT", nullable: true),
                PublishedYear = table.Column<int>(type: "INTEGER", nullable: true),
                PublishedYearSource = table.Column<string>(type: "TEXT", nullable: true),
                Pages = table.Column<int>(type: "INTEGER", nullable: true),
                Isbn = table.Column<string>(type: "TEXT", nullable: true),
                Description = table.Column<string>(type: "TEXT", nullable: true),
                SeriesJson = table.Column<string>(type: "TEXT", nullable: true),
                GenresJson = table.Column<string>(type: "TEXT", nullable: true),
                Compilation = table.Column<bool>(type: "INTEGER", nullable: true),
                CheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BookLookups", x => x.TorrentId);
                table.ForeignKey(
                    name: "FK_BookLookups_Torrents_TorrentId",
                    column: x => x.TorrentId,
                    principalTable: "Torrents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BookLookups");
    }
}
