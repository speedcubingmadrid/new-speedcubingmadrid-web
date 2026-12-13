using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Messaging.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailBounces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "email_bounces",
                schema: "messaging",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    gmail_message_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    recipient = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    permanent = table.Column<bool>(type: "boolean", nullable: false),
                    bounced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_bounces", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_email_bounces_created_at",
                schema: "messaging",
                table: "email_bounces",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_email_bounces_gmail_message_id",
                schema: "messaging",
                table: "email_bounces",
                column: "gmail_message_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_bounces",
                schema: "messaging");
        }
    }
}
