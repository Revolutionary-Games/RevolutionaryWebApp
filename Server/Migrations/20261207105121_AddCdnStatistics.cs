using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace RevolutionaryWebApp.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddCdnStatistics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cdn_log_fetch_states",
                columns: table => new
                {
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    zone_type = table.Column<int>(type: "integer", nullable: false),
                    fetched_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_success_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    total_fetched_requests = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cdn_log_fetch_states", x => x.pull_zone_id);
                });

            migrationBuilder.CreateTable(
                name: "cdn_networks",
                columns: table => new
                {
                    asn = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cdn_networks", x => x.asn);
                });

            migrationBuilder.CreateTable(
                name: "cdn_user_agents",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    user_agent = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    client_type = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    major_version = table.Column<int>(type: "integer", nullable: true),
                    operating_system = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    device_type = table.Column<int>(type: "integer", nullable: false),
                    first_seen = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cdn_user_agents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cdn_visitor_salts",
                columns: table => new
                {
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    salt = table.Column<byte[]>(type: "bytea", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cdn_visitor_salts", x => x.date);
                });

            migrationBuilder.CreateTable(
                name: "download_abuse_alerts",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    token_hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: true),
                    issued_to_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    issued_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    token_expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    file_size = table.Column<long>(type: "bigint", nullable: true),
                    reasons = table.Column<int>(type: "integer", nullable: false),
                    estimated_downloads = table.Column<double>(type: "double precision", nullable: false),
                    requests = table.Column<int>(type: "integer", nullable: false),
                    bytes_sent = table.Column<long>(type: "bigint", nullable: false),
                    distinct_addresses = table.Column<int>(type: "integer", nullable: false),
                    distinct_networks = table.Column<int>(type: "integer", nullable: false),
                    distinct_countries = table.Column<int>(type: "integer", nullable: false),
                    expired_uses = table.Column<int>(type: "integer", nullable: false),
                    addresses = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    countries = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    networks = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    first_seen = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_seen = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    acknowledged = table.Column<bool>(type: "boolean", nullable: false),
                    acknowledged_by_id = table.Column<long>(type: "bigint", nullable: true),
                    acknowledged_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_download_abuse_alerts", x => x.id);
                    table.ForeignKey(
                        name: "fk_download_abuse_alerts_users_acknowledged_by_id",
                        column: x => x.acknowledged_by_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_download_abuse_alerts_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "page_daily_views",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    versioned_page_id = table.Column<long>(type: "bigint", nullable: false),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    views = table.Column<long>(type: "bigint", nullable: false),
                    visitors = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_page_daily_views", x => x.id);
                    table.ForeignKey(
                        name: "fk_page_daily_views_versioned_pages_versioned_page_id",
                        column: x => x.versioned_page_id,
                        principalTable: "versioned_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "website_daily_dimension_stats",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    dimension = table.Column<int>(type: "integer", nullable: false),
                    key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    count = table.Column<long>(type: "bigint", nullable: false),
                    visitors = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_website_daily_dimension_stats", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "website_daily_stats",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    requests = table.Column<long>(type: "bigint", nullable: false),
                    bytes_sent = table.Column<long>(type: "bigint", nullable: false),
                    cached_requests = table.Column<long>(type: "bigint", nullable: false),
                    success_responses = table.Column<long>(type: "bigint", nullable: false),
                    redirect_responses = table.Column<long>(type: "bigint", nullable: false),
                    client_error_responses = table.Column<long>(type: "bigint", nullable: false),
                    server_error_responses = table.Column<long>(type: "bigint", nullable: false),
                    page_views = table.Column<long>(type: "bigint", nullable: false),
                    visitors = table.Column<long>(type: "bigint", nullable: false),
                    sessions = table.Column<long>(type: "bigint", nullable: false),
                    bounced_sessions = table.Column<long>(type: "bigint", nullable: false),
                    total_session_seconds = table.Column<long>(type: "bigint", nullable: false),
                    bot_requests = table.Column<long>(type: "bigint", nullable: false),
                    bot_page_views = table.Column<long>(type: "bigint", nullable: false),
                    bot_visitors = table.Column<long>(type: "bigint", nullable: false),
                    feed_requests = table.Column<long>(type: "bigint", nullable: false),
                    feed_readers = table.Column<long>(type: "bigint", nullable: false),
                    not_found_requests = table.Column<long>(type: "bigint", nullable: false),
                    downloads = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_website_daily_stats", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "website_hourly_stats",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    hour = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    requests = table.Column<long>(type: "bigint", nullable: false),
                    bytes_sent = table.Column<long>(type: "bigint", nullable: false),
                    page_views = table.Column<long>(type: "bigint", nullable: false),
                    visitors = table.Column<long>(type: "bigint", nullable: false),
                    bot_requests = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_website_hourly_stats", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "website_monthly_dimension_stats",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    dimension = table.Column<int>(type: "integer", nullable: false),
                    key = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    count = table.Column<long>(type: "bigint", nullable: false),
                    visitors = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_website_monthly_dimension_stats", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "website_monthly_stats",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    days = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    requests = table.Column<long>(type: "bigint", nullable: false),
                    bytes_sent = table.Column<long>(type: "bigint", nullable: false),
                    cached_requests = table.Column<long>(type: "bigint", nullable: false),
                    success_responses = table.Column<long>(type: "bigint", nullable: false),
                    redirect_responses = table.Column<long>(type: "bigint", nullable: false),
                    client_error_responses = table.Column<long>(type: "bigint", nullable: false),
                    server_error_responses = table.Column<long>(type: "bigint", nullable: false),
                    page_views = table.Column<long>(type: "bigint", nullable: false),
                    visitors = table.Column<long>(type: "bigint", nullable: false),
                    sessions = table.Column<long>(type: "bigint", nullable: false),
                    bounced_sessions = table.Column<long>(type: "bigint", nullable: false),
                    total_session_seconds = table.Column<long>(type: "bigint", nullable: false),
                    bot_requests = table.Column<long>(type: "bigint", nullable: false),
                    bot_page_views = table.Column<long>(type: "bigint", nullable: false),
                    bot_visitors = table.Column<long>(type: "bigint", nullable: false),
                    feed_requests = table.Column<long>(type: "bigint", nullable: false),
                    feed_readers = table.Column<long>(type: "bigint", nullable: false),
                    not_found_requests = table.Column<long>(type: "bigint", nullable: false),
                    downloads = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_website_monthly_stats", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cdn_request_logs",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pull_zone_id = table.Column<long>(type: "bigint", nullable: false),
                    timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status_code = table.Column<int>(type: "integer", nullable: false),
                    cache_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    bytes_sent = table.Column<long>(type: "bigint", nullable: false),
                    path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    token_hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    token_expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    referrer = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    country_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    asn = table.Column<int>(type: "integer", nullable: true),
                    ja4 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ip_prefix = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    visitor_hash = table.Column<byte[]>(type: "bytea", maxLength: 16, nullable: false),
                    user_agent_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    client_type = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cdn_request_logs", x => x.request_id);
                    table.ForeignKey(
                        name: "fk_cdn_request_logs_cdn_user_agents_user_agent_id",
                        column: x => x.user_agent_id,
                        principalTable: "cdn_user_agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cdn_request_logs_pull_zone_id_timestamp",
                table: "cdn_request_logs",
                columns: new[] { "pull_zone_id", "timestamp" });

            migrationBuilder.CreateIndex(
                name: "ix_cdn_request_logs_token_hash",
                table: "cdn_request_logs",
                column: "token_hash");

            migrationBuilder.CreateIndex(
                name: "ix_cdn_request_logs_user_agent_id",
                table: "cdn_request_logs",
                column: "user_agent_id");

            migrationBuilder.CreateIndex(
                name: "ix_cdn_user_agents_hash",
                table: "cdn_user_agents",
                column: "hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_download_abuse_alerts_acknowledged",
                table: "download_abuse_alerts",
                column: "acknowledged");

            migrationBuilder.CreateIndex(
                name: "ix_download_abuse_alerts_acknowledged_by_id",
                table: "download_abuse_alerts",
                column: "acknowledged_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_download_abuse_alerts_created_at",
                table: "download_abuse_alerts",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_download_abuse_alerts_token_hash",
                table: "download_abuse_alerts",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_download_abuse_alerts_user_id",
                table: "download_abuse_alerts",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_page_daily_views_date",
                table: "page_daily_views",
                column: "date");

            migrationBuilder.CreateIndex(
                name: "ix_page_daily_views_versioned_page_id_pull_zone_id_date",
                table: "page_daily_views",
                columns: new[] { "versioned_page_id", "pull_zone_id", "date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_website_daily_dimension_stats_date",
                table: "website_daily_dimension_stats",
                column: "date");

            migrationBuilder.CreateIndex(
                name: "ix_website_daily_dimension_stats_pull_zone_id_date_dimension_k",
                table: "website_daily_dimension_stats",
                columns: new[] { "pull_zone_id", "date", "dimension", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_website_daily_stats_date",
                table: "website_daily_stats",
                column: "date");

            migrationBuilder.CreateIndex(
                name: "ix_website_daily_stats_pull_zone_id_date",
                table: "website_daily_stats",
                columns: new[] { "pull_zone_id", "date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_website_hourly_stats_hour",
                table: "website_hourly_stats",
                column: "hour");

            migrationBuilder.CreateIndex(
                name: "ix_website_hourly_stats_pull_zone_id_hour",
                table: "website_hourly_stats",
                columns: new[] { "pull_zone_id", "hour" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_website_monthly_dimension_stats_pull_zone_id_month_dimensio",
                table: "website_monthly_dimension_stats",
                columns: new[] { "pull_zone_id", "month", "dimension", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_website_monthly_stats_pull_zone_id_month",
                table: "website_monthly_stats",
                columns: new[] { "pull_zone_id", "month" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cdn_log_fetch_states");

            migrationBuilder.DropTable(
                name: "cdn_networks");

            migrationBuilder.DropTable(
                name: "cdn_request_logs");

            migrationBuilder.DropTable(
                name: "cdn_visitor_salts");

            migrationBuilder.DropTable(
                name: "download_abuse_alerts");

            migrationBuilder.DropTable(
                name: "page_daily_views");

            migrationBuilder.DropTable(
                name: "website_daily_dimension_stats");

            migrationBuilder.DropTable(
                name: "website_daily_stats");

            migrationBuilder.DropTable(
                name: "website_hourly_stats");

            migrationBuilder.DropTable(
                name: "website_monthly_dimension_stats");

            migrationBuilder.DropTable(
                name: "website_monthly_stats");

            migrationBuilder.DropTable(
                name: "cdn_user_agents");
        }
    }
}
