using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace RevolutionaryWebApp.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddMediaFolderAccessRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "media_folder_access_rules",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:IdentitySequenceOptions", "'1000', '1', '', '', 'False', '1'")
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    folder_id = table.Column<long>(type: "bigint", nullable: false),
                    group = table.Column<int>(type: "integer", nullable: true),
                    user_id = table.Column<long>(type: "bigint", nullable: true),
                    permissions = table.Column<int>(type: "integer", nullable: false),
                    type = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_media_folder_access_rules", x => x.id);
                    table.CheckConstraint("single_target_check", "(\"group\" IS NULL) <> (user_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_media_folder_access_rules_media_folders_folder_id",
                        column: x => x.folder_id,
                        principalTable: "media_folders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_media_folder_access_rules_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "media_folder_access_rules",
                columns: new[] { "id", "folder_id", "group", "permissions", "type", "user_id" },
                values: new object[,]
                {
                    { 1L, 4L, 11, 19, 0, null },
                    { 2L, 4L, 3, 19, 0, null }
                });

            migrationBuilder.UpdateData(
                table: "media_folders",
                keyColumn: "id",
                keyValue: 4L,
                column: "content_write_access",
                value: 3);

            migrationBuilder.CreateIndex(
                name: "ix_media_folder_access_rules_folder_id",
                table: "media_folder_access_rules",
                column: "folder_id");

            migrationBuilder.CreateIndex(
                name: "ix_media_folder_access_rules_user_id",
                table: "media_folder_access_rules",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "media_folder_access_rules");

            migrationBuilder.UpdateData(
                table: "media_folders",
                keyColumn: "id",
                keyValue: 4L,
                column: "content_write_access",
                value: 7);
        }
    }
}
