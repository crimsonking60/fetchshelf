using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddHardcoverReadMarks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "HardcoverReadMarks",
            columns: table => new
            {
                HardcoverBookId = table.Column<long>(type: "INTEGER", nullable: false),
                TorrentId = table.Column<string>(type: "TEXT", nullable: false),
                MarkedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HardcoverReadMarks", x => new { x.HardcoverBookId, x.TorrentId });
                table.ForeignKey(
                    name: "FK_HardcoverReadMarks_Torrents_TorrentId",
                    column: x => x.TorrentId,
                    principalTable: "Torrents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_HardcoverReadMarks_TorrentId",
            table: "HardcoverReadMarks",
            column: "TorrentId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "HardcoverReadMarks");
    }
}
