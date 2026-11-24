using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Audit.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddActorEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "actor_email",
                schema: "audit",
                table: "audit_log",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "actor_email",
                schema: "audit",
                table: "audit_log");
        }
    }
}
