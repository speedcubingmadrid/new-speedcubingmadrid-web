using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.League.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFamilyRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "competition_count",
                schema: "league",
                table: "person_ranks",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "records",
                schema: "league",
                table: "person_ranks",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.CreateTable(
                name: "family_requests",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    effective_season_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    resolved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_family_requests", x => x.id);
                    table.CheckConstraint("ck_family_requests_approved", "status <> 'approved' OR effective_season_id IS NOT NULL");
                    table.CheckConstraint("ck_family_requests_kind", "kind IN ('join','leave')");
                    table.CheckConstraint("ck_family_requests_status", "status IN ('pending','approved','rejected','cancelled')");
                    table.ForeignKey(
                        name: "fk_family_requests_seasons_effective_season_id",
                        column: x => x.effective_season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_family_requests_account",
                schema: "league",
                table: "family_requests",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_family_requests_effective_season_id",
                schema: "league",
                table: "family_requests",
                column: "effective_season_id");

            migrationBuilder.CreateIndex(
                name: "ix_family_requests_status",
                schema: "league",
                table: "family_requests",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_family_requests_pending",
                schema: "league",
                table: "family_requests",
                column: "account_id",
                unique: true,
                filter: "status = 'pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "family_requests",
                schema: "league");

            migrationBuilder.DropColumn(
                name: "competition_count",
                schema: "league",
                table: "person_ranks");

            migrationBuilder.DropColumn(
                name: "records",
                schema: "league",
                table: "person_ranks");
        }
    }
}
