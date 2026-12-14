using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddHardcoverFollows : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "HardcoverId",
            table: "Follows",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "NothingOnMamAt",
            table: "Follows",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "StoppedFollows",
            columns: table => new
            {
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                NameKey = table.Column<string>(type: "TEXT", nullable: false),
                StoppedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StoppedFollows", x => new { x.Kind, x.NameKey });
            });

        // The series stopped before are kept, as stopped series (FollowKind.Series = 0).
        migrationBuilder.Sql("INSERT INTO StoppedFollows (Kind, NameKey, StoppedAt) SELECT 0, NameKey, StoppedAt FROM StoppedSeries;");

        migrationBuilder.DropTable(
            name: "StoppedSeries");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "HardcoverId",
            table: "Follows");

        migrationBuilder.DropColumn(
            name: "NothingOnMamAt",
            table: "Follows");

        migrationBuilder.CreateTable(
            name: "StoppedSeries",
            columns: table => new
            {
                NameKey = table.Column<string>(type: "TEXT", nullable: false),
                StoppedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StoppedSeries", x => x.NameKey);
            });

        migrationBuilder.Sql("INSERT INTO StoppedSeries (NameKey, StoppedAt) SELECT NameKey, StoppedAt FROM StoppedFollows WHERE Kind = 0;");

        migrationBuilder.DropTable(
            name: "StoppedFollows");
    }
}
