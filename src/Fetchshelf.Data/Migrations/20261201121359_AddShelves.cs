using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddShelves : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Shelves",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Name = table.Column<string>(type: "TEXT", nullable: false, collation: "NOCASE"),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                RulesJson = table.Column<string>(type: "TEXT", nullable: true),
                Sort = table.Column<string>(type: "TEXT", nullable: true),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Shelves", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ShelfItems",
            columns: table => new
            {
                ShelfId = table.Column<int>(type: "INTEGER", nullable: false),
                TorrentId = table.Column<string>(type: "TEXT", nullable: false),
                AddedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ShelfItems", x => new { x.ShelfId, x.TorrentId });
                table.ForeignKey(
                    name: "FK_ShelfItems_Shelves_ShelfId",
                    column: x => x.ShelfId,
                    principalTable: "Shelves",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ShelfItems_Torrents_TorrentId",
                    column: x => x.TorrentId,
                    principalTable: "Torrents",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ShelfItems_TorrentId",
            table: "ShelfItems",
            column: "TorrentId");

        migrationBuilder.CreateIndex(
            name: "IX_Shelves_Name",
            table: "Shelves",
            column: "Name",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ShelfItems");

        migrationBuilder.DropTable(
            name: "Shelves");
    }
}
