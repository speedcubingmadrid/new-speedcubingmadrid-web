using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.League.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWcaReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "competition_reminders",
                schema: "league",
                columns: table => new
                {
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reminded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    matched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_competition_reminders", x => x.competition_wca_id);
                });

            migrationBuilder.CreateTable(
                name: "wca_matches",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    wca_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    dismissed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    dismissed_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wca_matches", x => x.id);
                    table.CheckConstraint("ck_wca_matches_status", "status IN ('pending','dismissed')");
                });

            migrationBuilder.CreateTable(
                name: "wca_reminders",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wca_reminders", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_wca_matches_account_wca",
                schema: "league",
                table: "wca_matches",
                columns: new[] { "account_id", "wca_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_wca_reminders_account",
                schema: "league",
                table: "wca_reminders",
                column: "account_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "competition_reminders",
                schema: "league");

            migrationBuilder.DropTable(
                name: "wca_matches",
                schema: "league");

            migrationBuilder.DropTable(
                name: "wca_reminders",
                schema: "league");
        }
    }
}
