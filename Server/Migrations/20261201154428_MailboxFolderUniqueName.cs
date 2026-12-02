using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations
{
    /// <inheritdoc />
    public partial class MailboxFolderUniqueName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_mailbox_folders_mailbox_id_source_id",
                table: "mailbox_folders");

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_folders_mailbox_id_source_id_full_name",
                table: "mailbox_folders",
                columns: new[] { "mailbox_id", "source_id", "full_name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_mailbox_folders_mailbox_id_source_id_full_name",
                table: "mailbox_folders");

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_folders_mailbox_id_source_id",
                table: "mailbox_folders",
                columns: new[] { "mailbox_id", "source_id" });
        }
    }
}
