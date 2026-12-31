using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.League.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLeagueJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "needs_review",
                schema: "league",
                table: "competition_results",
                newName: "full_tie");

            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    competition_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    flag = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    summary = table.Column<string>(type: "jsonb", nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.id);
                    table.CheckConstraint("ck_jobs_status", "status IN ('queued','running','succeeded','failed')");
                    table.ForeignKey(
                        name: "fk_jobs_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_season",
                schema: "league",
                table: "jobs",
                columns: new[] { "season_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "jobs",
                schema: "league");

            migrationBuilder.RenameColumn(
                name: "full_tie",
                schema: "league",
                table: "competition_results",
                newName: "needs_review");
        }
    }
}
