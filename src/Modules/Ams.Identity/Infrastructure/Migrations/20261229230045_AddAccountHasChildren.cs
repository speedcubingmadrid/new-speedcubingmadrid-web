using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountHasChildren : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "has_children",
                schema: "identity",
                table: "accounts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Guardians that already exist keep seeing "Hijos y tutores".
            migrationBuilder.Sql(
                "UPDATE identity.accounts SET has_children = true WHERE id IN "
                + "(SELECT guardian_account_id FROM identity.guardianships WHERE status = 'active');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "has_children",
                schema: "identity",
                table: "accounts");
        }
    }
}
