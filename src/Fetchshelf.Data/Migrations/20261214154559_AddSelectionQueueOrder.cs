using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddSelectionQueueOrder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PausedAt",
            table: "SelectedTorrents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Position",
            table: "SelectedTorrents",
            type: "REAL",
            nullable: false,
            defaultValue: 0.0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PausedAt",
            table: "SelectedTorrents");

        migrationBuilder.DropColumn(
            name: "Position",
            table: "SelectedTorrents");
    }
}
