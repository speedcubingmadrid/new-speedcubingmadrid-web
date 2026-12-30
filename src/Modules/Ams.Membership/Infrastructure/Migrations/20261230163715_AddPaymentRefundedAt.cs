using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Membership.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentRefundedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "refunded_at",
                schema: "membership",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            // Refunds recorded before this column: the last update is the best known refund date.
            migrationBuilder.Sql("UPDATE membership.payments SET refunded_at = updated_at WHERE refunded_amount > 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "refunded_at",
                schema: "membership",
                table: "payments");
        }
    }
}
