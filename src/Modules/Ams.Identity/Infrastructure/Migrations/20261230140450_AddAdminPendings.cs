using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminPendings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "duplicate_dismissals",
                schema: "identity",
                columns: table => new
                {
                    account_a = table.Column<Guid>(type: "uuid", nullable: false),
                    account_b = table.Column<Guid>(type: "uuid", nullable: false),
                    dismissed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dismissed_by_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_duplicate_dismissals", x => new { x.account_a, x.account_b });
                    table.ForeignKey(
                        name: "fk_duplicate_dismissals_accounts_account_a",
                        column: x => x.account_a,
                        principalSchema: "identity",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_duplicate_dismissals_accounts_account_b",
                        column: x => x.account_b,
                        principalSchema: "identity",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "wca_conflicts",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    wca_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    owner_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempted_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reviewed_by_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wca_conflicts", x => x.id);
                    table.ForeignKey(
                        name: "fk_wca_conflicts_accounts_attempted_account_id",
                        column: x => x.attempted_account_id,
                        principalSchema: "identity",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_wca_conflicts_accounts_owner_account_id",
                        column: x => x.owner_account_id,
                        principalSchema: "identity",
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_duplicate_dismissals_account_b",
                schema: "identity",
                table: "duplicate_dismissals",
                column: "account_b");

            migrationBuilder.CreateIndex(
                name: "ix_wca_conflicts_attempted_account_id",
                schema: "identity",
                table: "wca_conflicts",
                column: "attempted_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_wca_conflicts_owner_account_id",
                schema: "identity",
                table: "wca_conflicts",
                column: "owner_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_wca_conflicts_reviewed_at",
                schema: "identity",
                table: "wca_conflicts",
                column: "reviewed_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "duplicate_dismissals",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "wca_conflicts",
                schema: "identity");
        }
    }
}
