using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.League.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddNightlyCompetitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "rescore_pending",
                schema: "league",
                table: "season_competitions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "removed_competitions",
                schema: "league",
                columns: table => new
                {
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_removed_competitions", x => new { x.season_id, x.competition_wca_id });
                    table.ForeignKey(
                        name: "fk_removed_competitions_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "removed_competitions",
                schema: "league");

            migrationBuilder.DropColumn(
                name: "rescore_pending",
                schema: "league",
                table: "season_competitions");
        }
    }
}
