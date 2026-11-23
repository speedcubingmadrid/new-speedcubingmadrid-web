using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Messaging.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailLogScrubbedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "scrubbed_at",
                schema: "messaging",
                table: "email_log",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "scrubbed_at",
                schema: "messaging",
                table: "email_log");
        }
    }
}
