using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using NpgsqlTypes;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations;

/// <inheritdoc />
public partial class _20261217071734_AddSuggestions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "unused_since",
            table: "media_files",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "suggestion_settings",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                sidebar_markdown = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                roadmap_intro_markdown = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                new_suggestion_hint = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_settings", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "suggestion_tags",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                slug = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                color = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                user_selectable = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_tags", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "suggestions",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                slug = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                raw_markdown = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                author_id = table.Column<long>(type: "bigint", nullable: true),
                imported_author_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                status = table.Column<int>(type: "integer", nullable: false),
                duplicate_of_id = table.Column<long>(type: "bigint", nullable: true),
                response_markdown = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                responded_by_id = table.Column<long>(type: "bigint", nullable: true),
                responded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                imported_responder_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                vote_count = table.Column<int>(type: "integer", nullable: false),
                imported_vote_count = table.Column<int>(type: "integer", nullable: false),
                comment_count = table.Column<int>(type: "integer", nullable: false),
                last_activity_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                trending_score = table.Column<double>(type: "double precision", nullable: false),
                edited_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                edited_by_id = table.Column<long>(type: "bigint", nullable: true),
                hidden = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                search_vector = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: true)
                    .Annotation("Npgsql:TsVectorConfig", "english")
                    .Annotation("Npgsql:TsVectorProperties", new[] { "title", "raw_markdown" }),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestions", x => x.id);
                table.ForeignKey(
                    name: "fk_suggestions_suggestions_duplicate_of_id",
                    column: x => x.duplicate_of_id,
                    principalTable: "suggestions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_suggestions_users_author_id",
                    column: x => x.author_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_suggestions_users_edited_by_id",
                    column: x => x.edited_by_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_suggestions_users_responded_by_id",
                    column: x => x.responded_by_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "suggestion_comments",
            columns: table => new
            {
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                suggestion_id = table.Column<long>(type: "bigint", nullable: false),
                author_id = table.Column<long>(type: "bigint", nullable: true),
                imported_author_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                raw_markdown = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                edited_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                edited_by_id = table.Column<long>(type: "bigint", nullable: true),
                hidden = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_comments", x => x.id);
                table.ForeignKey(
                    name: "fk_suggestion_comments_suggestions_suggestion_id",
                    column: x => x.suggestion_id,
                    principalTable: "suggestions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_suggestion_comments_users_author_id",
                    column: x => x.author_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_suggestion_comments_users_edited_by_id",
                    column: x => x.edited_by_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "suggestion_subscriptions",
            columns: table => new
            {
                suggestion_id = table.Column<long>(type: "bigint", nullable: false),
                user_id = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_subscriptions", x => new { x.suggestion_id, x.user_id });
                table.ForeignKey(
                    name: "fk_suggestion_subscriptions_suggestions_suggestion_id",
                    column: x => x.suggestion_id,
                    principalTable: "suggestions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_suggestion_subscriptions_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "suggestion_tag_assignments",
            columns: table => new
            {
                suggestions_id = table.Column<long>(type: "bigint", nullable: false),
                tags_id = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_tag_assignments", x => new { x.suggestions_id, x.tags_id });
                table.ForeignKey(
                    name: "fk_suggestion_tag_assignments_suggestion_tags_tags_id",
                    column: x => x.tags_id,
                    principalTable: "suggestion_tags",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_suggestion_tag_assignments_suggestions_suggestions_id",
                    column: x => x.suggestions_id,
                    principalTable: "suggestions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "suggestion_votes",
            columns: table => new
            {
                suggestion_id = table.Column<long>(type: "bigint", nullable: false),
                user_id = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_votes", x => new { x.suggestion_id, x.user_id });
                table.ForeignKey(
                    name: "fk_suggestion_votes_suggestions_suggestion_id",
                    column: x => x.suggestion_id,
                    principalTable: "suggestions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_suggestion_votes_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "suggestion_comment_reactions",
            columns: table => new
            {
                comment_id = table.Column<long>(type: "bigint", nullable: false),
                user_id = table.Column<long>(type: "bigint", nullable: false),
                reaction = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_suggestion_comment_reactions", x => new { x.comment_id, x.user_id, x.reaction });
                table.ForeignKey(
                    name: "fk_suggestion_comment_reactions_suggestion_comments_comment_id",
                    column: x => x.comment_id,
                    principalTable: "suggestion_comments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_suggestion_comment_reactions_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_comment_reactions_user_id",
            table: "suggestion_comment_reactions",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_comments_author_id",
            table: "suggestion_comments",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_comments_edited_by_id",
            table: "suggestion_comments",
            column: "edited_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_comments_suggestion_id_created_at",
            table: "suggestion_comments",
            columns: new[] { "suggestion_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_subscriptions_user_id",
            table: "suggestion_subscriptions",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_tag_assignments_tags_id",
            table: "suggestion_tag_assignments",
            column: "tags_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_tags_name",
            table: "suggestion_tags",
            column: "name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_tags_slug",
            table: "suggestion_tags",
            column: "slug",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_suggestion_votes_user_id_created_at",
            table: "suggestion_votes",
            columns: new[] { "user_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_author_id",
            table: "suggestions",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_comment_count",
            table: "suggestions",
            column: "comment_count");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_created_at",
            table: "suggestions",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_duplicate_of_id",
            table: "suggestions",
            column: "duplicate_of_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_edited_by_id",
            table: "suggestions",
            column: "edited_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_last_activity_at",
            table: "suggestions",
            column: "last_activity_at");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_responded_by_id",
            table: "suggestions",
            column: "responded_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_search_vector",
            table: "suggestions",
            column: "search_vector")
            .Annotation("Npgsql:IndexMethod", "GIN");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_status_deleted",
            table: "suggestions",
            columns: new[] { "status", "deleted" });

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_trending_score",
            table: "suggestions",
            column: "trending_score");

        migrationBuilder.CreateIndex(
            name: "ix_suggestions_vote_count",
            table: "suggestions",
            column: "vote_count");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "suggestion_comment_reactions");

        migrationBuilder.DropTable(
            name: "suggestion_settings");

        migrationBuilder.DropTable(
            name: "suggestion_subscriptions");

        migrationBuilder.DropTable(
            name: "suggestion_tag_assignments");

        migrationBuilder.DropTable(
            name: "suggestion_votes");

        migrationBuilder.DropTable(
            name: "suggestion_comments");

        migrationBuilder.DropTable(
            name: "suggestion_tags");

        migrationBuilder.DropTable(
            name: "suggestions");

        migrationBuilder.DropColumn(
            name: "unused_since",
            table: "media_files");
    }
}
