using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using NpgsqlTypes;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddWikiPublishing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_permalink",
                table: "versioned_pages");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_title",
                table: "versioned_pages");

            migrationBuilder.AddColumn<string>(
                name: "thriveopedia_internal_name",
                table: "versioned_pages",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "thriveopedia_notice",
                table: "versioned_pages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "thriveopedia_stages",
                table: "versioned_pages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "wiki_category_id",
                table: "versioned_pages",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "wiki_search_text",
                table: "versioned_pages",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "wiki_search_vector",
                table: "versioned_pages",
                type: "tsvector",
                nullable: true)
                .Annotation("Npgsql:TsVectorConfig", "simple")
                .Annotation("Npgsql:TsVectorProperties", new[] { "title", "wiki_search_text" });

            migrationBuilder.AddColumn<bool>(
                name: "wiki_web_only",
                table: "versioned_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "wiki_visibility",
                table: "page_versions",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "wiki_categories",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    permalink = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    parent_id = table.Column<long>(type: "bigint", nullable: true),
                    introduction = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: true),
                    thriveopedia_section = table.Column<int>(type: "integer", nullable: true),
                    thriveopedia_stages = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wiki_categories", x => x.id);
                    table.ForeignKey(
                        name: "fk_wiki_categories_wiki_categories_parent_id",
                        column: x => x.parent_id,
                        principalTable: "wiki_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_permalink",
                table: "versioned_pages",
                column: "permalink",
                unique: true,
                filter: "type <> 3 AND permalink IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_permalink1",
                table: "versioned_pages",
                column: "permalink",
                unique: true,
                filter: "type = 3 AND permalink IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_title",
                table: "versioned_pages",
                column: "title",
                unique: true,
                filter: "type <> 3");

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_title1",
                table: "versioned_pages",
                column: "title",
                unique: true,
                filter: "type = 3");

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_wiki_category_id",
                table: "versioned_pages",
                column: "wiki_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_wiki_search_vector",
                table: "versioned_pages",
                column: "wiki_search_vector",
                filter: "type = 3 AND NOT deleted")
                .Annotation("Npgsql:IndexMethod", "GIN");

            migrationBuilder.CreateIndex(
                name: "ix_wiki_categories_parent_id",
                table: "wiki_categories",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_wiki_categories_permalink",
                table: "wiki_categories",
                column: "permalink",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_wiki_categories_thriveopedia_section",
                table: "wiki_categories",
                column: "thriveopedia_section",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_versioned_pages_wiki_categories_wiki_category_id",
                table: "versioned_pages",
                column: "wiki_category_id",
                principalTable: "wiki_categories",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_versioned_pages_wiki_categories_wiki_category_id",
                table: "versioned_pages");

            migrationBuilder.DropTable(
                name: "wiki_categories");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_permalink",
                table: "versioned_pages");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_permalink1",
                table: "versioned_pages");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_title",
                table: "versioned_pages");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_title1",
                table: "versioned_pages");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_wiki_category_id",
                table: "versioned_pages");

            migrationBuilder.DropIndex(
                name: "ix_versioned_pages_wiki_search_vector",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "thriveopedia_internal_name",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "thriveopedia_notice",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "thriveopedia_stages",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "wiki_category_id",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "wiki_search_text",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "wiki_search_vector",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "wiki_web_only",
                table: "versioned_pages");

            migrationBuilder.DropColumn(
                name: "wiki_visibility",
                table: "page_versions");

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_permalink",
                table: "versioned_pages",
                column: "permalink",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_versioned_pages_title",
                table: "versioned_pages",
                column: "title",
                unique: true);
        }
    }
}
