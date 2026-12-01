using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations
{
    /// <inheritdoc />
    public partial class MailboxMoveToFolder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "pending_move_folder_id",
                table: "mailbox_messages",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_messages_pending_move_folder_id",
                table: "mailbox_messages",
                column: "pending_move_folder_id");

            migrationBuilder.AddForeignKey(
                name: "fk_mailbox_messages_mailbox_folders_pending_move_folder_id",
                table: "mailbox_messages",
                column: "pending_move_folder_id",
                principalTable: "mailbox_folders",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_mailbox_messages_mailbox_folders_pending_move_folder_id",
                table: "mailbox_messages");

            migrationBuilder.DropIndex(
                name: "ix_mailbox_messages_pending_move_folder_id",
                table: "mailbox_messages");

            migrationBuilder.DropColumn(
                name: "pending_move_folder_id",
                table: "mailbox_messages");
        }
    }
}
