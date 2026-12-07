using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddListItemSizes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "AudioSizeBytes",
            table: "ListItems",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "EbookSizeBytes",
            table: "ListItems",
            type: "INTEGER",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AudioSizeBytes",
            table: "ListItems");

        migrationBuilder.DropColumn(
            name: "EbookSizeBytes",
            table: "ListItems");
    }
}
