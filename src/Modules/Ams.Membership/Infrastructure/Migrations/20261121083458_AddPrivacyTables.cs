using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Membership.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPrivacyTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deletion_requests",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    handled_by_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    handled_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deletion_requests", x => x.id);
                    table.CheckConstraint("ck_deletion_requests_outcome", "outcome IS NULL OR outcome IN ('erased', 'rejected', 'handled')");
                    table.CheckConstraint("ck_deletion_requests_status", "status IN ('open', 'handled')");
                });

            migrationBuilder.CreateTable(
                name: "retention_notices",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_retention_notices", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_deletion_requests_requested_at",
                schema: "membership",
                table: "deletion_requests",
                column: "requested_at");

            migrationBuilder.CreateIndex(
                name: "ux_deletion_requests_open_per_account",
                schema: "membership",
                table: "deletion_requests",
                column: "account_id",
                unique: true,
                filter: "status = 'open'");

            migrationBuilder.CreateIndex(
                name: "ix_retention_notices_account_id_kind",
                schema: "membership",
                table: "retention_notices",
                columns: new[] { "account_id", "kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "deletion_requests",
                schema: "membership");

            migrationBuilder.DropTable(
                name: "retention_notices",
                schema: "membership");
        }
    }
}
