using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Messaging.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "email_log",
                schema: "messaging",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    template = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    category = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recipients = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    reply_to = table.Column<string>(type: "text", nullable: true),
                    model_json = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    deduplication_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_log", x => x.id);
                    table.CheckConstraint("ck_email_log_status", "status IN ('queued', 'sent', 'failed', 'skipped')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_email_log_account_id",
                schema: "messaging",
                table: "email_log",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_log_created_at",
                schema: "messaging",
                table: "email_log",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_email_log_deduplication_key",
                schema: "messaging",
                table: "email_log",
                column: "deduplication_key",
                unique: true,
                filter: "deduplication_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_log",
                schema: "messaging");
        }
    }
}
