using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Audit.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLegalRecordsAndRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "legal_records",
                schema: "audit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    entity = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    keep_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_legal_records", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_legal_records_entity_entity_id",
                schema: "audit",
                table: "legal_records",
                columns: new[] { "entity", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_legal_records_keep_until",
                schema: "audit",
                table: "legal_records",
                column: "keep_until");

            // Still append-only, except for the daily retention job: it sets ams.audit_purge for its transaction and may
            // only delete rows older than 6 years (board decision 2026-12-12). UPDATE and TRUNCATE stay forbidden.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION audit.forbid_audit_log_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE'
                        AND current_setting('ams.audit_purge', true) = 'on'
                        AND OLD.occurred_at < now() - interval '6 years' THEN
                        RETURN OLD;
                    END IF;
                    RAISE EXCEPTION 'audit.audit_log is append-only (% not allowed)', TG_OP
                        USING ERRCODE = 'integrity_constraint_violation';
                END;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION audit.forbid_audit_log_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'audit.audit_log is append-only (% not allowed)', TG_OP
                        USING ERRCODE = 'integrity_constraint_violation';
                END;
                $$;
                """);

            migrationBuilder.DropTable(
                name: "legal_records",
                schema: "audit");
        }
    }
}
