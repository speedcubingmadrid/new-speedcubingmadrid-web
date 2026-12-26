using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWcaAccountLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "wca_not_yet_at",
                schema: "identity",
                table: "accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_accounts_wca_user_id",
                schema: "identity",
                table: "accounts",
                column: "wca_user_id",
                unique: true,
                filter: "wca_user_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_accounts_wca_user_id",
                schema: "identity",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "wca_not_yet_at",
                schema: "identity",
                table: "accounts");
        }
    }
}
