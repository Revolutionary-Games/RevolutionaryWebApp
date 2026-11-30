using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddManagedMailboxes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "address",
                table: "mailboxes",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "archived",
                table: "mailboxes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "imap_host",
                table: "mailboxes",
                type: "character varying(253)",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "imap_port",
                table: "mailboxes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "normalized_address",
                table: "mailboxes",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "protected_password",
                table: "mailboxes",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "sending_enabled",
                table: "mailboxes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "smtp_host",
                table: "mailboxes",
                type: "character varying(253)",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "smtp_port",
                table: "mailboxes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_id",
                table: "mailboxes",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "version",
                table: "mailboxes",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "mailbox_deliveries",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    mailbox_id = table.Column<long>(type: "bigint", nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    recipient = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    requested_by_id = table.Column<long>(type: "bigint", nullable: true),
                    attempt_by_id = table.Column<long>(type: "bigint", nullable: true),
                    requires_grant = table.Column<bool>(type: "boolean", nullable: false),
                    is_test = table.Column<bool>(type: "boolean", nullable: false),
                    quota_day = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    submission_started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    failure_since = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false),
                    mime = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mailbox_deliveries", x => x.id);
                    table.ForeignKey(
                        name: "fk_mailbox_deliveries_mailboxes_mailbox_id",
                        column: x => x.mailbox_id,
                        principalTable: "mailboxes",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_mailbox_deliveries_users_attempt_by_id",
                        column: x => x.attempt_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_mailbox_deliveries_users_requested_by_id",
                        column: x => x.requested_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "mailbox_folders",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    mailbox_id = table.Column<long>(type: "bigint", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    full_name = table.Column<string>(type: "text", nullable: false),
                    delimiter = table.Column<char>(type: "character(1)", nullable: true),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    selectable = table.Column<bool>(type: "boolean", nullable: false),
                    uid_validity = table.Column<long>(type: "bigint", nullable: false),
                    synced_uid_next = table.Column<long>(type: "bigint", nullable: true),
                    synced_mod_seq = table.Column<decimal>(type: "numeric", nullable: false),
                    synced_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mailbox_folders", x => x.id);
                    table.ForeignKey(
                        name: "fk_mailbox_folders_mailboxes_mailbox_id",
                        column: x => x.mailbox_id,
                        principalTable: "mailboxes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mailbox_grants",
                columns: table => new
                {
                    mailbox_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    can_send = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mailbox_grants", x => new { x.mailbox_id, x.user_id });
                    table.ForeignKey(
                        name: "fk_mailbox_grants_mailboxes_mailbox_id",
                        column: x => x.mailbox_id,
                        principalTable: "mailboxes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_mailbox_grants_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "mailbox_send_quotas",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mailbox_send_quotas", x => new { x.user_id, x.day });
                });

            migrationBuilder.CreateTable(
                name: "mailbox_messages",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    folder_id = table.Column<long>(type: "bigint", nullable: false),
                    uid = table.Column<long>(type: "bigint", nullable: false),
                    subject = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    sender = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    is_read = table.Column<bool>(type: "boolean", nullable: false),
                    remote_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    read_sync_pending = table.Column<bool>(type: "boolean", nullable: false),
                    pending_move = table.Column<int>(type: "integer", nullable: true),
                    move_error = table.Column<string>(type: "text", nullable: true),
                    mime = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mailbox_messages", x => x.id);
                    table.ForeignKey(
                        name: "fk_mailbox_messages_mailbox_folders_folder_id",
                        column: x => x.folder_id,
                        principalTable: "mailbox_folders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "mailboxes",
                keyColumn: "id",
                keyValue: 1L,
                columns: new[] { "address", "archived", "imap_host", "imap_port", "normalized_address", "protected_password", "sending_enabled", "smtp_host", "smtp_port", "source_id", "version" },
                values: new object[] { null, false, null, null, null, null, false, null, null, new Guid("00000000-0000-0000-0000-000000000000"), new Guid("00000000-0000-0000-0000-000000000000") });

            migrationBuilder.CreateIndex(
                name: "ix_mailboxes_normalized_address",
                table: "mailboxes",
                column: "normalized_address",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_deliveries_attempt_by_id",
                table: "mailbox_deliveries",
                column: "attempt_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_deliveries_mailbox_id_source_id_status_sent_at",
                table: "mailbox_deliveries",
                columns: new[] { "mailbox_id", "source_id", "status", "sent_at" });

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_deliveries_requested_by_id",
                table: "mailbox_deliveries",
                column: "requested_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_deliveries_status_id",
                table: "mailbox_deliveries",
                columns: new[] { "status", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_folders_mailbox_id_source_id",
                table: "mailbox_folders",
                columns: new[] { "mailbox_id", "source_id" });

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_grants_user_id",
                table: "mailbox_grants",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_messages_folder_id_received_at_id",
                table: "mailbox_messages",
                columns: new[] { "folder_id", "received_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_messages_folder_id_uid",
                table: "mailbox_messages",
                columns: new[] { "folder_id", "uid" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_mailbox_send_quotas_day",
                table: "mailbox_send_quotas",
                column: "day");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "mailbox_deliveries");

            migrationBuilder.DropTable(
                name: "mailbox_grants");

            migrationBuilder.DropTable(
                name: "mailbox_messages");

            migrationBuilder.DropTable(
                name: "mailbox_send_quotas");

            migrationBuilder.DropTable(
                name: "mailbox_folders");

            migrationBuilder.DropIndex(
                name: "ix_mailboxes_normalized_address",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "address",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "archived",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "imap_host",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "imap_port",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "normalized_address",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "protected_password",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "sending_enabled",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "smtp_host",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "smtp_port",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "source_id",
                table: "mailboxes");

            migrationBuilder.DropColumn(
                name: "version",
                table: "mailboxes");
        }
    }
}
