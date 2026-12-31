using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.League.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialLeague : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "league");

            migrationBuilder.CreateTable(
                name: "opt_outs",
                schema: "league",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opt_outs", x => x.account_id);
                });

            migrationBuilder.CreateTable(
                name: "person_ranks",
                schema: "league",
                columns: table => new
                {
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ranks = table.Column<string>(type: "jsonb", nullable: false),
                    not_found = table.Column<bool>(type: "boolean", nullable: false),
                    fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person_ranks", x => x.wca_id);
                });

            migrationBuilder.CreateTable(
                name: "seasons",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    max_per_division = table.Column<int>(type: "integer", nullable: false),
                    max_points = table.Column<int>(type: "integer", nullable: false),
                    family_max_points = table.Column<int>(type: "integer", nullable: false),
                    events = table.Column<List<string>>(type: "text[]", nullable: false),
                    family_events = table.Column<List<string>>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    rebalanced = table.Column<bool>(type: "boolean", nullable: false),
                    family_held = table.Column<bool>(type: "boolean", nullable: false),
                    proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    close_proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_seasons", x => x.id);
                    table.CheckConstraint("ck_seasons_dates", "ends_on >= starts_on");
                    table.CheckConstraint("ck_seasons_status", "status IN ('draft','running','closing','closed')");
                });

            migrationBuilder.CreateTable(
                name: "manual_adjustments",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    points = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_manual_adjustments", x => x.id);
                    table.CheckConstraint("ck_manual_adjustments_reason", "length(reason) BETWEEN 3 AND 500");
                    table.ForeignKey(
                        name: "fk_manual_adjustments_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "max_rankings_snapshots",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    track = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ranks = table.Column<string>(type: "jsonb", nullable: false),
                    calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_max_rankings_snapshots", x => x.id);
                    table.ForeignKey(
                        name: "fk_max_rankings_snapshots_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "participants",
                schema: "league",
                columns: table => new
                {
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    track = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    division = table.Column<int>(type: "integer", nullable: false),
                    sor_ams = table.Column<long>(type: "bigint", nullable: false),
                    joined_as = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_participants", x => new { x.season_id, x.account_id });
                    table.CheckConstraint("ck_participants_track", "track IN ('standard','family')");
                    table.ForeignKey(
                        name: "fk_participants_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "season_competitions",
                schema: "league",
                columns: table => new
                {
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    category = table.Column<int>(type: "integer", nullable: false),
                    results_snapshot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_season_competitions", x => new { x.season_id, x.competition_wca_id });
                    table.CheckConstraint("ck_season_competitions_category", "category BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "fk_season_competitions_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sor_ams_snapshots",
                schema: "league",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    track = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    value = table.Column<long>(type: "bigint", nullable: false),
                    ranks = table.Column<string>(type: "jsonb", nullable: false),
                    max_rankings_snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sor_ams_snapshots", x => x.id);
                    table.ForeignKey(
                        name: "fk_sor_ams_snapshots_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "standings",
                schema: "league",
                columns: table => new
                {
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    track = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    division = table.Column<int>(type: "integer", nullable: false),
                    points = table.Column<int>(type: "integer", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: false),
                    tied = table.Column<bool>(type: "boolean", nullable: false),
                    sor_ams = table.Column<long>(type: "bigint", nullable: false),
                    movement = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    next_division = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_standings", x => new { x.season_id, x.account_id });
                    table.CheckConstraint("ck_standings_movement", "movement IN ('up','down','stay')");
                    table.ForeignKey(
                        name: "fk_standings_seasons_season_id",
                        column: x => x.season_id,
                        principalSchema: "league",
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "competition_results",
                schema: "league",
                columns: table => new
                {
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competition_wca_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    track = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    division = table.Column<int>(type: "integer", nullable: false),
                    sor = table.Column<int>(type: "integer", nullable: false),
                    overall_position = table.Column<int>(type: "integer", nullable: false),
                    division_position = table.Column<int>(type: "integer", nullable: false),
                    division_order = table.Column<int>(type: "integer", nullable: false),
                    tied = table.Column<bool>(type: "boolean", nullable: false),
                    tie_break_sor_ams = table.Column<long>(type: "bigint", nullable: true),
                    points = table.Column<int>(type: "integer", nullable: false),
                    needs_review = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_competition_results", x => new { x.season_id, x.competition_wca_id, x.account_id });
                    table.ForeignKey(
                        name: "fk_competition_results_season_competitions_season_id_competiti",
                        columns: x => new { x.season_id, x.competition_wca_id },
                        principalSchema: "league",
                        principalTable: "season_competitions",
                        principalColumns: new[] { "season_id", "competition_wca_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_competition_results_account",
                schema: "league",
                table: "competition_results",
                columns: new[] { "season_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_manual_adjustments_season_account",
                schema: "league",
                table: "manual_adjustments",
                columns: new[] { "season_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_max_rankings_snapshots_season",
                schema: "league",
                table: "max_rankings_snapshots",
                columns: new[] { "season_id", "track", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_participants_account",
                schema: "league",
                table: "participants",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ux_participants_season_wca",
                schema: "league",
                table: "participants",
                columns: new[] { "season_id", "wca_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_seasons_code",
                schema: "league",
                table: "seasons",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sor_ams_snapshots_season_account",
                schema: "league",
                table: "sor_ams_snapshots",
                columns: new[] { "season_id", "account_id", "kind" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "competition_results",
                schema: "league");

            migrationBuilder.DropTable(
                name: "manual_adjustments",
                schema: "league");

            migrationBuilder.DropTable(
                name: "max_rankings_snapshots",
                schema: "league");

            migrationBuilder.DropTable(
                name: "opt_outs",
                schema: "league");

            migrationBuilder.DropTable(
                name: "participants",
                schema: "league");

            migrationBuilder.DropTable(
                name: "person_ranks",
                schema: "league");

            migrationBuilder.DropTable(
                name: "sor_ams_snapshots",
                schema: "league");

            migrationBuilder.DropTable(
                name: "standings",
                schema: "league");

            migrationBuilder.DropTable(
                name: "season_competitions",
                schema: "league");

            migrationBuilder.DropTable(
                name: "seasons",
                schema: "league");
        }
    }
}
