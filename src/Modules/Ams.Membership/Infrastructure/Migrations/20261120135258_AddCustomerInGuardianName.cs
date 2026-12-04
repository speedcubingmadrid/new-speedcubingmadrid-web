using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Membership.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerInGuardianName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "customer_in_guardian_name",
                schema: "membership",
                table: "members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Customers created before this column existed: a member that still has guardian data was a minor at checkout.
            migrationBuilder.Sql(
                "UPDATE membership.members SET customer_in_guardian_name = true WHERE stripe_customer_id IS NOT NULL AND guardian_name IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "customer_in_guardian_name",
                schema: "membership",
                table: "members");
        }
    }
}
