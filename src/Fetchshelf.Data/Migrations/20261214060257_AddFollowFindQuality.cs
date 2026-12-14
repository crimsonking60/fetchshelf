using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fetchshelf.Data.Migrations;

/// <inheritdoc />
public partial class AddFollowFindQuality : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "FileTypes",
            table: "FollowFinds",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MetadataMissing",
            table: "FollowFinds",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "MetadataQuality",
            table: "FollowFinds",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "FileTypes",
            table: "FollowFinds");

        migrationBuilder.DropColumn(
            name: "MetadataMissing",
            table: "FollowFinds");

        migrationBuilder.DropColumn(
            name: "MetadataQuality",
            table: "FollowFinds");
    }
}
