using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWcaNameAndUnlink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "had_password",
                schema: "identity",
                table: "external_logins",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "wca_name",
                schema: "identity",
                table: "accounts",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "had_password",
                schema: "identity",
                table: "external_logins");

            migrationBuilder.DropColumn(
                name: "wca_name",
                schema: "identity",
                table: "accounts");
        }
    }
}
