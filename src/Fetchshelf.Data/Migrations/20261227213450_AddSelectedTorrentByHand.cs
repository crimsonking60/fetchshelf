using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddSelectedTorrentByHand : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "ByHand",
            table: "SelectedTorrents",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        // The Search page's selections are known by their grabber name. Those made on the Following and Lists pages share
        // their job's name and can't be told apart, so they count as a job's.
        migrationBuilder.Sql("UPDATE SelectedTorrents SET ByHand = 1 WHERE GrabberName = 'Manual search'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ByHand",
            table: "SelectedTorrents");
    }
}
