using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddSelectionLastOutcome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LastOutcome",
            table: "SelectedTorrents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LastOutcomeAt",
            table: "SelectedTorrents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LastOutcomeDetail",
            table: "SelectedTorrents",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LastOutcome",
            table: "SelectedTorrents");

        migrationBuilder.DropColumn(
            name: "LastOutcomeAt",
            table: "SelectedTorrents");

        migrationBuilder.DropColumn(
            name: "LastOutcomeDetail",
            table: "SelectedTorrents");
    }
}
