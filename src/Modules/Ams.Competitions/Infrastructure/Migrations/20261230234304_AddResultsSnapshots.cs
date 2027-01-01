using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Competitions.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddResultsSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "results_snapshots",
                schema: "competitions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    result_count = table.Column<int>(type: "integer", nullable: false),
                    fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_results_snapshots", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_results_snapshots_competition",
                schema: "competitions",
                table: "results_snapshots",
                columns: new[] { "competition_wca_id", "fetched_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "results_snapshots",
                schema: "competitions");
        }
    }
}
