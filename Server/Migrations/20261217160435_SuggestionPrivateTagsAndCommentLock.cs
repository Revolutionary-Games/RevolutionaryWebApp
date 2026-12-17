using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations;

/// <inheritdoc />
public partial class _20261217160435_SuggestionPrivateTagsAndCommentLock : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "comments_locked",
            table: "suggestions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "is_private",
            table: "suggestion_tags",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "comments_locked",
            table: "suggestions");

        migrationBuilder.DropColumn(
            name: "is_private",
            table: "suggestion_tags");
    }
}
