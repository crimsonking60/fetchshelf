using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddLibraryCheckIgnores : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LibraryCheckIgnores",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Path = table.Column<string>(type: "TEXT", nullable: false),
                IsFolder = table.Column<bool>(type: "INTEGER", nullable: false),
                LibraryName = table.Column<string>(type: "TEXT", nullable: true),
                IgnoredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LibraryCheckIgnores", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LibraryCheckIgnores_Path",
            table: "LibraryCheckIgnores",
            column: "Path",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "LibraryCheckIgnores");
    }
}
