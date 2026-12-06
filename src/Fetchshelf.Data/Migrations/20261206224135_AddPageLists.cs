using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddPageLists : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "JobName",
            table: "Lists",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Source",
            table: "Lists",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PageLists",
            columns: table => new
            {
                ListId = table.Column<string>(type: "TEXT", nullable: false),
                Kind = table.Column<string>(type: "TEXT", nullable: false),
                Toml = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PageLists", x => x.ListId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PageLists");

        migrationBuilder.DropColumn(
            name: "JobName",
            table: "Lists");

        migrationBuilder.DropColumn(
            name: "Source",
            table: "Lists");
    }
}
