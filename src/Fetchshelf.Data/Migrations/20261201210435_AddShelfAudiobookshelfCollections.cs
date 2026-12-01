using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddShelfAudiobookshelfCollections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "InAudiobookshelf",
            table: "Shelves",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "ShelfAbsCollections",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                ShelfId = table.Column<int>(type: "INTEGER", nullable: false),
                AbsLibraryId = table.Column<string>(type: "TEXT", nullable: false),
                CollectionId = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ShelfAbsCollections", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ShelfAbsCollections_ShelfId_AbsLibraryId",
            table: "ShelfAbsCollections",
            columns: new[] { "ShelfId", "AbsLibraryId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ShelfAbsCollections");

        migrationBuilder.DropColumn(
            name: "InAudiobookshelf",
            table: "Shelves");
    }
}
