using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGuardianshipActingAs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "acting_as_account_id",
                schema: "identity",
                table: "sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sessions_acting_as_account_id",
                schema: "identity",
                table: "sessions",
                column: "acting_as_account_id");

            migrationBuilder.AddForeignKey(
                name: "fk_sessions_accounts_acting_as_account_id",
                schema: "identity",
                table: "sessions",
                column: "acting_as_account_id",
                principalSchema: "identity",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sessions_accounts_acting_as_account_id",
                schema: "identity",
                table: "sessions");

            migrationBuilder.DropIndex(
                name: "ix_sessions_acting_as_account_id",
                schema: "identity",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "acting_as_account_id",
                schema: "identity",
                table: "sessions");
        }
    }
}
